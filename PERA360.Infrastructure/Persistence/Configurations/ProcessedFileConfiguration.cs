using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PERA360.Domain.Entities;

namespace PERA360.Infrastructure.Persistence.Configurations;

public class ProcessedFileConfiguration : IEntityTypeConfiguration<ProcessedFile>
{
    public void Configure(EntityTypeBuilder<ProcessedFile> e)
    {
        e.ToTable("processed_files");
        e.HasKey(p => p.Id);

        e.Property(p => p.FilePath).HasMaxLength(1024).IsRequired();
        e.Property(p => p.FileName).HasMaxLength(256).IsRequired();
        e.Property(p => p.SourceFolder).HasMaxLength(1024).IsRequired();
        e.Property(p => p.Status).HasMaxLength(16).IsRequired();
        e.Property(p => p.OfficerId).HasMaxLength(32);
        e.Property(p => p.ErrorMessage).HasMaxLength(4000);

        // Index over (FilePath, FileSizeBytes, LastWriteTimeUtc) is what lets
        // the watcher cheaply ask "have we seen this exact file before?".
        // Not unique because nvarchar(1024) blows past SQL Server's
        // 900/1700-byte unique-key limit when combined with the size + mtime
        // columns; the watcher does its own existence check in code anyway.
        e.HasIndex(p => new { p.FilePath, p.FileSizeBytes, p.LastWriteTimeUtc })
            .HasDatabaseName("ix_processed_files_path_size_mtime");

        e.HasIndex(p => p.Status).HasDatabaseName("ix_processed_files_status");
        e.HasIndex(p => p.DiscoveredAt).HasDatabaseName("ix_processed_files_discovered");

        // Optional FK to Recording — set when processing succeeds.
        e.HasOne(p => p.Recording)
            .WithMany()
            .HasForeignKey(p => p.RecordingId)
            .OnDelete(DeleteBehavior.SetNull);
    }
}
