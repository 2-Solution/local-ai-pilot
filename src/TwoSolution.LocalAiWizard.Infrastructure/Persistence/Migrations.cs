using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Microsoft.EntityFrameworkCore.Migrations.Operations.Builders;

namespace TwoSolution.LocalAiWizard.Infrastructure.Persistence;

/// <summary>The first schema (ADR 0011), written for both providers: column types come from each provider's mapping of
/// the CLR type, JSON documents are jsonb on PostgreSQL and TEXT on SQLite, identity columns carry both providers'
/// annotations (each ignores the other's).</summary>
[DbContext(typeof(WizardDbContext))]
[Migration("20261225120000_Initial")]
internal sealed class Initial : Migration
{
    protected override void Up(MigrationBuilder b)
    {
        var json = b.ActiveProvider == WizardDbContext.Npgsql ? "jsonb" : "TEXT";
        b.CreateTable("choices", t => new
        {
            id = t.Column<int>(nullable: false),
            selected = t.Column<string>(type: json, nullable: false),
            imported = t.Column<bool>(nullable: false),
            applied = t.Column<string>(type: json, nullable: true),
            previous = t.Column<string>(type: json, nullable: true),
            tool_probes = t.Column<string>(type: json, nullable: true),
        }, constraints: t => t.PrimaryKey("pk_choices", x => x.id));
        b.CreateTable("history", t => new
        {
            id = Identity(t.Column<long>(nullable: false)),
            position = t.Column<int>(nullable: false),
            main = t.Column<string>(nullable: false),
            fallback = t.Column<string>(nullable: false),
            ts = t.Column<string>(nullable: false),
        }, constraints: t => t.PrimaryKey("pk_history", x => x.id));
        b.CreateTable("ratings", t => new
        {
            id = t.Column<string>(nullable: false),
            model = t.Column<string>(nullable: false),
            role = t.Column<string>(nullable: false),
            verdict = t.Column<string>(nullable: false),
            usecases = t.Column<string>(nullable: false),
            comment = t.Column<string>(nullable: false),
            reason = t.Column<string>(nullable: false),
            who = t.Column<string>(nullable: false),
            ts = t.Column<string>(nullable: false),
        }, constraints: t => t.PrimaryKey("pk_ratings", x => x.id));
        b.CreateIndex("ix_ratings_model", "ratings", "model");
        b.CreateTable("pending_switch", t => new
        {
            id = t.Column<int>(nullable: false),
            data = t.Column<string>(type: json, nullable: false),
        }, constraints: t => t.PrimaryKey("pk_pending_switch", x => x.id));
        b.CreateTable("snapshots", t => new
        {
            id = Identity(t.Column<long>(nullable: false)),
            fetched = t.Column<string>(nullable: false),
            saved_at = t.Column<string>(nullable: false),
            data = t.Column<string>(type: json, nullable: false),
        }, constraints: t => t.PrimaryKey("pk_snapshots", x => x.id));
        b.CreateTable("source_status", t => new
        {
            source_id = t.Column<string>(nullable: false),
            last_refresh = t.Column<string>(nullable: true),
            rows = t.Column<int>(nullable: false),
            unmapped = t.Column<int>(nullable: false),
            error = t.Column<string>(nullable: true),
            refused = t.Column<bool>(nullable: false),
            dropped = t.Column<int>(nullable: false),
        }, constraints: t => t.PrimaryKey("pk_source_status", x => x.source_id));
        b.CreateTable("findings", t => new
        {
            id = Identity(t.Column<long>(nullable: false)),
            @checked = t.Column<string>(name: "checked", nullable: true),
            data = t.Column<string>(type: json, nullable: false),
        }, constraints: t => t.PrimaryKey("pk_findings", x => x.id));
        b.CreateTable("metadata", t => new
        {
            repository = t.Column<string>(nullable: false),
            data = t.Column<string>(type: json, nullable: false),
        }, constraints: t => t.PrimaryKey("pk_metadata", x => x.repository));
    }

    static OperationBuilder<AddColumnOperation> Identity(OperationBuilder<AddColumnOperation> c)
        => c.Annotation("Sqlite:Autoincrement", true)
            .Annotation("Npgsql:ValueGenerationStrategy", Npgsql.EntityFrameworkCore.PostgreSQL.Metadata.NpgsqlValueGenerationStrategy.IdentityByDefaultColumn);

    protected override void Down(MigrationBuilder b)
    {
        foreach (var t in new[] { "metadata", "findings", "source_status", "snapshots", "pending_switch", "ratings", "history", "choices" }) b.DropTable(t);
    }
}
