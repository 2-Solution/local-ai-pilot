"""Records what whichllm and llmfit recommend for every scenario profile (ADR 0015).

Runs inside the pinned container (tests/Comparison/Dockerfile), never on the host:
  docker build -t lap-cmp tests/Comparison
  docker run --rm -v "$PWD/tests/Scenarios:/scenarios:ro" -v "$OUT:/out" lap-cmp python3 /scenarios/../Comparison/record.py
(the exact call is in ADR 0015). Writes <out>/competitors.json: per tool, per profile and
tool use case, the top 10 with the fields the comparison reads, plus versions and the date. The host's own hardware
is never recorded (the tools are given each profile explicitly).
"""
import datetime, json, os, subprocess, sys, tempfile

SCEN = sys.argv[1] if len(sys.argv) > 1 else "/scenarios/scenarios.json"
OUT = sys.argv[2] if len(sys.argv) > 2 else "/out/competitors.json"
TOP = 10

# our use case -> the tool's closest ranking profile (whichllm: general | coding | math; llmfit: general | coding |
# reasoning | chat)
WHICHLLM = {"programming": "coding"}
LLMFIT = {"programming": "coding", "research": "reasoning", "support": "chat"}
USE_CASES = ["", "programming", "legal", "medical", "research", "data", "office", "creative", "support"]


def run(cmd, env=None):
    p = subprocess.run(cmd, capture_output=True, text=True, timeout=600, env=env)
    if p.returncode != 0:
        return None, (p.stderr or p.stdout).strip()[-400:]
    try:
        return json.loads(p.stdout), None
    except json.JSONDecodeError as e:
        return None, f"not JSON: {e}"


def whichllm_args(p):
    ram = p.get("ramGb") or p.get("memoryGb")
    if p.get("unified"):
        return ["--gpu", "Apple M3 Max", "--vram", str(p["memoryGb"]), "--bandwidth", str(p["bwGbs"]), "--ram-bandwidth", str(p["bwGbs"])]
    if not p["gpus"]:
        return ["--cpu-only", "--ram-budget", f"{int(ram)}GB", "--ram-bandwidth", str(p["ramBwGbs"])]
    g = p["gpus"]
    if len(g) > 1:   # whichllm simulates several GPUs only by name (no --vram); 2x RTX 3090 = 2x 24 GB
        return ["--gpu", f"{len(g)}x RTX 3090", "--ram-budget", f"{int(ram)}GB", "--ram-bandwidth", str(p["ramBwGbs"])]
    name = g[0].get("name") or "RTX 4090"
    return ["--gpu", name, "--vram", str(g[0]["vramGb"]), "--bandwidth", str(g[0]["bwGbs"]),
            "--ram-budget", f"{int(ram)}GB", "--ram-bandwidth", str(p["ramBwGbs"])]


def llmfit_args(p, tmp):
    """GPUs via the documented --memory/--ram overrides; CPU-only and unified memory via a hardware profile file."""
    if p.get("unified") or not p["gpus"]:
        name = f"lap-{p['id']}"
        hw = {"total_ram_gb": p.get("memoryGb") or p["ramGb"], "unified_memory": bool(p.get("unified"))}
        if p.get("unified"):
            hw["gpu_memory_bandwidth_gbps"] = p["bwGbs"]
            hw["ddr_bandwidth_gbps"] = p["bwGbs"]
        else:
            hw["ddr_bandwidth_gbps"] = p["ramBwGbs"]
        path = os.path.join(tmp, name + ".json")
        with open(path, "w") as f:
            json.dump({"schema_version": 1, "name": name, "hardware": hw}, f)
        return ["--profile", path]
    vram = sum(g["vramGb"] for g in p["gpus"])
    return ["--memory", f"{vram:g}G", "--ram", f"{p['ramGb']:g}G"]


def keep_whichllm(m):
    return {k: m.get(k) for k in ("rank", "model_id", "artifact_repo_id", "quant_type", "parameter_count", "file_size_bytes",
                                  "estimated_tok_per_sec", "speed_confidence", "fit_type", "quality_score", "benchmark_status",
                                  "benchmark_source", "benchmark_basis", "engine")}


def keep_llmfit(m):
    return {"name": m.get("name"), "params_b": m.get("params_b"), "quant": m.get("best_quant"), "is_moe": m.get("is_moe"),
            "estimated_tps": m.get("estimated_tps"), "speed_method": (m.get("estimate_basis") or {}).get("method"),
            "fit_level": m.get("fit_level"), "run_mode": m.get("run_mode"), "score": m.get("score"),
            "score_components": m.get("score_components"), "memory_required_gb": m.get("memory_required_gb"),
            "runtime": m.get("runtime"), "release_date": m.get("release_date")}


def main():
    spec = json.load(open(SCEN))
    out = {"recorded_at": datetime.datetime.now(datetime.timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ"), "tools": {}}
    v_w, _ = subprocess.run(["whichllm", "--version"], capture_output=True, text=True).stdout.strip(), None
    v_l = subprocess.run(["llmfit", "--version"], capture_output=True, text=True).stdout.strip()
    out["tools"]["whichllm"] = {"version": v_w, "runs": {}}
    out["tools"]["llmfit"] = {"version": v_l, "runs": {}}
    env = dict(os.environ, NO_COLOR="1", HOME="/tmp/home")
    with tempfile.TemporaryDirectory() as tmp:
        for p in spec["profiles"]:
            for uc in USE_CASES:
                wp = WHICHLLM.get(uc, "general")
                key = f"{p['id']}|{wp}"
                if key not in out["tools"]["whichllm"]["runs"]:
                    d, err = run(["whichllm", *whichllm_args(p), "--profile", wp, "--top", str(TOP), "--json", "--ignore-disk"], env)
                    out["tools"]["whichllm"]["runs"][key] = {"args": " ".join(whichllm_args(p)), "error": err,
                                                             "models": [keep_whichllm(m) for m in (d or {}).get("models", [])]}
                lp = LLMFIT.get(uc, "general")
                key = f"{p['id']}|{lp}"
                if key not in out["tools"]["llmfit"]["runs"]:
                    args = llmfit_args(p, tmp)
                    d, err = run(["llmfit", *args, "recommend", "--json", "-n", str(TOP), "--use-case", lp, "--no-dashboard", "--no-cluster"], env)
                    out["tools"]["llmfit"]["runs"][key] = {"args": " ".join(a if not a.startswith(tmp) else "<profile>" for a in args), "error": err,
                                                           "models": [keep_llmfit(m) for m in (d or {}).get("models", [])]}
                print(p["id"], uc or "general", file=sys.stderr, flush=True)
    os.makedirs(os.path.dirname(OUT), exist_ok=True)
    with open(OUT, "w") as f:
        json.dump(out, f, indent=1)


if __name__ == "__main__":
    main()
