// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Aquavelle.Infrastructure.Data;

public sealed class AquavelleDbContext : DbContext
{
    // SQLite retains the ticks, but not Kind, for these app-owned UTC columns.
    // Keep this conversion at persistence; external archive dates remain strictly validated.
    private static readonly ValueConverter<DateTime, DateTime> StoredUtcDate = new(
        value => value, value => DateTime.SpecifyKind(value, DateTimeKind.Utc));

    public AquavelleDbContext(DbContextOptions<AquavelleDbContext> options) : base(options) { }

    public DbSet<AppProfile> AppProfiles => Set<AppProfile>();
    public DbSet<LocalProject> LocalProjects => Set<LocalProject>();
    public DbSet<WorkspaceEntry> WorkspaceEntries => Set<WorkspaceEntry>();
    public DbSet<LocalAttachment> LocalAttachments => Set<LocalAttachment>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<AppProfile>(entity =>
        {
            entity.ToTable("app_profiles");
            entity.HasKey(profile => profile.Id);
            entity.Property(profile => profile.DisplayName).HasMaxLength(100).IsRequired();
            entity.Property(profile => profile.PreferredCurrency).HasConversion<string>().HasMaxLength(10).IsRequired();
            entity.Property(profile => profile.CreatedAtUtc).HasConversion(StoredUtcDate).IsRequired();
        });
        modelBuilder.Entity<LocalProject>(entity =>
        {
            entity.ToTable("local_projects");
            entity.HasKey(project => project.Id);
            entity.Property(project => project.Title).HasMaxLength(200).IsRequired();
            entity.Property(project => project.Description).HasMaxLength(8000).IsRequired();
            entity.Property(project => project.CreatedAtUtc).HasConversion(StoredUtcDate);
            entity.Property(project => project.UpdatedAtUtc).HasConversion(StoredUtcDate);
        });
        modelBuilder.Entity<WorkspaceEntry>(entity =>
        {
            entity.ToTable("workspace_entries");
            entity.HasKey(entry => entry.Id);
            entity.Property(entry => entry.Kind).HasConversion<string>().HasMaxLength(20).IsRequired();
            entity.Property(entry => entry.Title).HasMaxLength(200).IsRequired();
            entity.Property(entry => entry.Body).HasMaxLength(100000).IsRequired();
            entity.Property(entry => entry.CreatedAtUtc).HasConversion(StoredUtcDate);
            entity.Property(entry => entry.UpdatedAtUtc).HasConversion(StoredUtcDate);
            entity.HasOne<LocalProject>().WithMany().HasForeignKey(entry => entry.ProjectId).OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(entry => entry.ProjectId);
        });
        modelBuilder.Entity<LocalAttachment>(entity =>
        {
            entity.ToTable("local_attachments"); entity.HasKey(item => item.Id);
            entity.Property(item => item.FileName).HasMaxLength(200).IsRequired();
            entity.Property(item => item.ContentType).HasMaxLength(100).IsRequired();
            entity.Property(item => item.CreatedAtUtc).HasConversion(StoredUtcDate);
            entity.HasOne<WorkspaceEntry>().WithMany().HasForeignKey(item => item.EntryId).OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(item => item.EntryId);
        });
    }
}
