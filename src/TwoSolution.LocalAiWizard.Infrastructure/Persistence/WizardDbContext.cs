using Microsoft.EntityFrameworkCore;

namespace TwoSolution.LocalAiWizard.Infrastructure.Persistence;

/// <summary>The service's database (ADR 0011): the choices (selected use cases, applied and previous setup, tool
/// probes), the switch history, the ratings, the waiting switch, the benchmark snapshots, the source status, the
/// findings and the metadata cache. SQLite (default, a file in Data:Dir) or PostgreSQL; JSON documents are jsonb on
/// PostgreSQL. One migration set serves both providers.</summary>
internal sealed class WizardDbContext(DbContextOptions<WizardDbContext> options) : DbContext(options)
{
    public const string Npgsql = "Npgsql.EntityFrameworkCore.PostgreSQL";

    public DbSet<ChoiceRow> Choices => Set<ChoiceRow>();
    public DbSet<HistoryRow> History => Set<HistoryRow>();
    public DbSet<RatingRow> Ratings => Set<RatingRow>();
    public DbSet<PendingRow> Pending => Set<PendingRow>();
    public DbSet<SnapshotRow> Snapshots => Set<SnapshotRow>();
    public DbSet<SourceRunRow> SourceRuns => Set<SourceRunRow>();
    public DbSet<FindingsRow> Findings => Set<FindingsRow>();
    public DbSet<MetadataRow> Metadata => Set<MetadataRow>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        var json = Database.ProviderName == Npgsql ? "jsonb" : "TEXT";
        b.Entity<ChoiceRow>(e =>
        {
            e.ToTable("choices").HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(x => x.Selected).HasColumnName("selected").HasColumnType(json);
            e.Property(x => x.Imported).HasColumnName("imported");
            e.Property(x => x.Applied).HasColumnName("applied").HasColumnType(json);
            e.Property(x => x.Previous).HasColumnName("previous").HasColumnType(json);
            e.Property(x => x.ToolProbes).HasColumnName("tool_probes").HasColumnType(json);
        });
        b.Entity<HistoryRow>(e =>
        {
            e.ToTable("history").HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.Position).HasColumnName("position");
            e.Property(x => x.Main).HasColumnName("main");
            e.Property(x => x.Fallback).HasColumnName("fallback");
            e.Property(x => x.Ts).HasColumnName("ts");
        });
        b.Entity<RatingRow>(e =>
        {
            e.ToTable("ratings").HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.Model).HasColumnName("model");
            e.Property(x => x.Role).HasColumnName("role");
            e.Property(x => x.Verdict).HasColumnName("verdict");
            e.Property(x => x.Usecases).HasColumnName("usecases");
            e.Property(x => x.Comment).HasColumnName("comment");
            e.Property(x => x.Reason).HasColumnName("reason");
            e.Property(x => x.Who).HasColumnName("who");
            e.Property(x => x.Ts).HasColumnName("ts");
            e.HasIndex(x => x.Model).HasDatabaseName("ix_ratings_model");
        });
        b.Entity<PendingRow>(e =>
        {
            e.ToTable("pending_switch").HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(x => x.Data).HasColumnName("data").HasColumnType(json);
        });
        b.Entity<SnapshotRow>(e =>
        {
            e.ToTable("snapshots").HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.Fetched).HasColumnName("fetched");
            e.Property(x => x.SavedAt).HasColumnName("saved_at");
            e.Property(x => x.Data).HasColumnName("data").HasColumnType(json);
        });
        b.Entity<SourceRunRow>(e =>
        {
            e.ToTable("source_status").HasKey(x => x.SourceId);
            e.Property(x => x.SourceId).HasColumnName("source_id");
            e.Property(x => x.LastRefresh).HasColumnName("last_refresh");
            e.Property(x => x.Rows).HasColumnName("rows");
            e.Property(x => x.Unmapped).HasColumnName("unmapped");
            e.Property(x => x.Error).HasColumnName("error");
            e.Property(x => x.Refused).HasColumnName("refused");
            e.Property(x => x.Dropped).HasColumnName("dropped");
        });
        b.Entity<FindingsRow>(e =>
        {
            e.ToTable("findings").HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.Checked).HasColumnName("checked");
            e.Property(x => x.Data).HasColumnName("data").HasColumnType(json);
        });
        b.Entity<MetadataRow>(e =>
        {
            e.ToTable("metadata").HasKey(x => x.Repository);
            e.Property(x => x.Repository).HasColumnName("repository");
            e.Property(x => x.Data).HasColumnName("data").HasColumnType(json);
        });
    }
}

internal sealed class ChoiceRow
{
    public int Id { get; set; } = 1;
    public string Selected { get; set; } = "[]";
    public bool Imported { get; set; }
    public string? Applied { get; set; }
    public string? Previous { get; set; }
    public string? ToolProbes { get; set; }
}

internal sealed class HistoryRow
{
    public long Id { get; set; }
    public int Position { get; set; }
    public string Main { get; set; } = "";
    public string Fallback { get; set; } = "";
    public string Ts { get; set; } = "";
}

internal sealed class RatingRow
{
    public string Id { get; set; } = "";
    public string Model { get; set; } = "";
    public string Role { get; set; } = "";
    public string Verdict { get; set; } = "";
    public string Usecases { get; set; } = "";
    public string Comment { get; set; } = "";
    public string Reason { get; set; } = "";
    public string Who { get; set; } = "";
    public string Ts { get; set; } = "";
}

internal sealed class PendingRow
{
    public int Id { get; set; } = 1;
    public string Data { get; set; } = "{}";
}

internal sealed class SnapshotRow
{
    public long Id { get; set; }
    public string Fetched { get; set; } = "";
    public string SavedAt { get; set; } = "";
    public string Data { get; set; } = "{}";
}

internal sealed class SourceRunRow
{
    public string SourceId { get; set; } = "";
    public string? LastRefresh { get; set; }
    public int Rows { get; set; }
    public int Unmapped { get; set; }
    public string? Error { get; set; }
    public bool Refused { get; set; }
    public int Dropped { get; set; }
}

internal sealed class FindingsRow
{
    public long Id { get; set; }
    public string? Checked { get; set; }
    public string Data { get; set; } = "{}";
}

internal sealed class MetadataRow
{
    public string Repository { get; set; } = "";
    public string Data { get; set; } = "{}";
}
