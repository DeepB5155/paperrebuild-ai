using Microsoft.EntityFrameworkCore;
using PaperRebuild.Domain.Entities;

namespace PaperRebuild.Infrastructure.Persistence;

public sealed class PaperRebuildDbContext(DbContextOptions<PaperRebuildDbContext> options)
    : DbContext(options)
{
    public DbSet<User> Users => Set<User>();
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();
    public DbSet<PasswordResetToken> PasswordResetTokens => Set<PasswordResetToken>();
    public DbSet<Project> Projects => Set<Project>();
    public DbSet<DocumentPage> DocumentPages => Set<DocumentPage>();
    public DbSet<Upload> Uploads => Set<Upload>();
    public DbSet<UploadPreprocessingResult> UploadPreprocessingResults => Set<UploadPreprocessingResult>();
    public DbSet<Fragment> Fragments => Set<Fragment>();
    public DbSet<FragmentFeature> FragmentFeatures => Set<FragmentFeature>();
    public DbSet<ReconstructionJob> ReconstructionJobs => Set<ReconstructionJob>();
    public DbSet<CandidateMatch> CandidateMatches => Set<CandidateMatch>();
    public DbSet<ReconstructionVersion> ReconstructionVersions => Set<ReconstructionVersion>();
    public DbSet<FragmentPlacement> FragmentPlacements => Set<FragmentPlacement>();
    public DbSet<ExportedFile> ExportedFiles => Set<ExportedFile>();
    public DbSet<AuditEvent> AuditEvents => Set<AuditEvent>();
    public DbSet<DocumentPageIntelligence> DocumentPageIntelligences => Set<DocumentPageIntelligence>();
    public DbSet<DocumentTextRegion> DocumentTextRegions => Set<DocumentTextRegion>();
    public DbSet<UserSubscription> UserSubscriptions => Set<UserSubscription>();
    public DbSet<UsageMeterEvent> UsageMeterEvents => Set<UsageMeterEvent>();
    public DbSet<BillingInvoice> BillingInvoices => Set<BillingInvoice>();
    public DbSet<BillingWebhookEvent> BillingWebhookEvents => Set<BillingWebhookEvent>();
    public DbSet<TeamWorkspace> TeamWorkspaces => Set<TeamWorkspace>();
    public DbSet<TeamMember> TeamMembers => Set<TeamMember>();
    public DbSet<TeamInvitation> TeamInvitations => Set<TeamInvitation>();
    public DbSet<ProjectShare> ProjectShares => Set<ProjectShare>();
    public DbSet<ReviewAssignment> ReviewAssignments => Set<ReviewAssignment>();
    public DbSet<ExternalApiKey> ExternalApiKeys => Set<ExternalApiKey>();
    public DbSet<AbuseReport> AbuseReports => Set<AbuseReport>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.HasPostgresExtension("pgcrypto");
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(PaperRebuildDbContext).Assembly);
    }
}
