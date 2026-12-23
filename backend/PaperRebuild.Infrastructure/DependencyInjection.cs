using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using PaperRebuild.Application.Abstractions;
using PaperRebuild.Domain.Entities;
using PaperRebuild.Infrastructure.Auth;
using PaperRebuild.Infrastructure.Commercial;
using PaperRebuild.Infrastructure.Features;
using PaperRebuild.Infrastructure.Fragments;
using PaperRebuild.Infrastructure.Health;
using PaperRebuild.Infrastructure.Intelligence;
using PaperRebuild.Infrastructure.Matching;
using PaperRebuild.Infrastructure.Options;
using PaperRebuild.Infrastructure.Persistence;
using PaperRebuild.Infrastructure.Projects;
using PaperRebuild.Infrastructure.Reconstruction;
using PaperRebuild.Infrastructure.Storage;
using PaperRebuild.Infrastructure.Uploads;
using StackExchange.Redis;

namespace PaperRebuild.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.AddSingleton(TimeProvider.System);

        services.Configure<StorageOptions>(configuration.GetSection(StorageOptions.SectionName));
        services.Configure<AiServiceOptions>(configuration.GetSection(AiServiceOptions.SectionName));
        services.Configure<JwtOptions>(configuration.GetSection(JwtOptions.SectionName));
        services.Configure<UploadOptions>(configuration.GetSection(UploadOptions.SectionName));

        var connectionString = configuration.GetConnectionString("Default")
            ?? "Host=localhost;Port=5432;Database=paperrebuild;Username=paperrebuild_app";

        services.AddDbContext<PaperRebuildDbContext>(options =>
            options.UseNpgsql(connectionString, npgsql =>
                npgsql.MigrationsAssembly(typeof(PaperRebuildDbContext).Assembly.FullName)));

        var redisConnection = configuration.GetSection("Redis")["Connection"] ?? "localhost:6379";
        services.AddSingleton<IConnectionMultiplexer>(_ =>
        {
            var configOptions = ConfigurationOptions.Parse(redisConnection);
            configOptions.AbortOnConnectFail = false;
            configOptions.ConnectTimeout = 2000;
            configOptions.SyncTimeout = 2000;
            return ConnectionMultiplexer.Connect(configOptions);
        });

        var aiBaseUrl = configuration.GetSection(AiServiceOptions.SectionName)["BaseUrl"] ?? "http://localhost:8000";
        var aiTimeoutSeconds = configuration.GetSection(AiServiceOptions.SectionName).GetValue<int?>("TimeoutSeconds") ?? 3;

        services.AddHttpClient("AiService", client =>
        {
            client.BaseAddress = new Uri(aiBaseUrl);
            client.Timeout = TimeSpan.FromSeconds(aiTimeoutSeconds);
        });

        services.AddHttpClient("AiPreprocessing", client =>
        {
            client.BaseAddress = new Uri(aiBaseUrl);
            client.Timeout = TimeSpan.FromSeconds(Math.Max(aiTimeoutSeconds, 180));
        });

        services.AddHttpClient("AiLargeScale", client =>
        {
            client.BaseAddress = new Uri(aiBaseUrl);
            client.Timeout = TimeSpan.FromSeconds(Math.Max(aiTimeoutSeconds, 180));
        });

        services.AddHttpClient("MinioHealth", client =>
        {
            client.Timeout = TimeSpan.FromSeconds(3);
        });

        services.AddScoped<IPasswordHasher<User>, PasswordHasher<User>>();
        services.AddScoped<IJwtTokenService, JwtTokenService>();
        services.AddScoped<IEmailSender, DevLogEmailSender>();
        services.AddScoped<IAuthService, AuthService>();
        services.AddScoped<IUserProfileService, UserProfileService>();
        services.AddScoped<IResourceOwnershipService, ResourceOwnershipService>();
        services.AddScoped<IProjectService, ProjectService>();
        services.AddScoped<IDocumentPageService, DocumentPageService>();
        services.AddScoped<IAiMultiPageClient, AiMultiPageClient>();
        services.AddScoped<IMultiPageService, MultiPageService>();
        services.AddSingleton<IObjectStorageService, MinioObjectStorageService>();
        services.AddSingleton<IImageInspectorService, ImageInspectorService>();
        services.AddScoped<IUploadService, UploadService>();
        services.AddScoped<IAiPreprocessingClient, AiPreprocessingClient>();
        services.AddScoped<IPreprocessingService, PreprocessingService>();
        services.AddScoped<IAiSegmentationClient, AiSegmentationClient>();
        services.AddScoped<IFragmentService, FragmentService>();
        services.AddScoped<IAiFeatureClient, AiFeatureClient>();
        services.AddScoped<IFeatureExtractionService, FeatureExtractionService>();
        services.AddScoped<IAiMatchingClient, AiMatchingClient>();
        services.AddScoped<IMatchingService, MatchingService>();
        services.AddScoped<IAiReconstructionClient, AiReconstructionClient>();
        services.AddScoped<IReconstructionSolverService, ReconstructionSolverService>();
        services.AddScoped<IAiRenderingClient, AiRenderingClient>();
        services.AddScoped<IOriginalRenderService, OriginalRenderService>();
        services.AddScoped<IReconstructionEditorService, ReconstructionEditorService>();
        services.AddScoped<IAiEnhancementExportClient, AiEnhancementExportClient>();
        services.AddScoped<IEnhancementService, EnhancementService>();
        services.AddSingleton<IAutoReconstructProgressHub, AutoReconstructProgressHub>();
        services.AddScoped<IAutoReconstructService, AutoReconstructService>();
        services.AddScoped<IExportService, ExportService>();
        services.AddScoped<IAiRestorationContentClient, AiRestorationContentClient>();
        services.AddScoped<IRestorationContentService, RestorationContentService>();
        services.AddScoped<IAiDocumentIntelligenceClient, AiDocumentIntelligenceClient>();
        services.AddScoped<IDocumentIntelligenceService, DocumentIntelligenceService>();
        services.AddScoped<IAiScaleClient, AiScaleClient>();
        services.AddScoped<IScaleOperationsService, ScaleOperationsService>();
        services.AddScoped<IBillingService, BillingService>();
        services.AddScoped<ITeamCollaborationService, TeamCollaborationService>();
        services.AddScoped<IAdminGovernanceService, AdminGovernanceService>();
        services.AddScoped<IExternalApiKeyService, ExternalApiKeyService>();
        services.AddScoped<IComplianceService, ComplianceService>();
        services.AddScoped<IJobManagementService, JobManagementService>();
        services.AddScoped<ISystemStatusService, SystemStatusService>();
        return services;
    }
}
