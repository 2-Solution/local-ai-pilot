FROM rust:1-slim AS llmfit
RUN cargo install --locked llmfit --version 1.1.27 -q
FROM python:3.12-slim
RUN pip install -q whichllm==0.6.11
COPY --from=llmfit /usr/local/cargo/bin/llmfit /usr/local/bin/llmfit
WORKDIR /work
