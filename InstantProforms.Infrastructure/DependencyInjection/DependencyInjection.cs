using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using InstantProforms.Application.Common.Interfaces;
using InstantProforms.Application.Common.Interfaces.Persistence;
using InstantProforms.Application.Common.Models;
using InstantProforms.Infrastructure.Persistence;
using InstantProforms.Infrastructure.Persistence.Repositories;
using InstantProforms.Infrastructure.Services;
using InstantProforms.Application.Features.Proforms;

namespace InstantProforms.Infrastructure.DependencyInjection;

/// <summary>
/// Provides dependency injection registrations for the infrastructure layer.
/// </summary>
public static class DependencyInjection
{
    /// <summary>
    /// Adds infrastructure services.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="configuration">The configuration.</param>
    /// <returns>The updated service collection.</returns>
    public static IServiceCollection AddInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("DefaultConnection")
            ?? throw new InvalidOperationException("Connection string 'DefaultConnection' was not found.");

        services.AddDbContext<AppDbContext>(options =>
            options.UseNpgsql(connectionString));

        services.Configure<JwtSettings>(configuration.GetSection("JwtSettings"));
        services.Configure<PlatformAdminSettings>(configuration.GetSection("PlatformAdminSettings"));

        services.AddScoped<IPasswordHasher, BcryptPasswordHasher>();
        services.AddScoped<IJwtTokenService, JwtTokenService>();
        services.AddScoped<IPlatformAdminAccessService, PlatformAdminAccessService>();

        services.AddScoped<ICompanyRepository, CompanyRepository>();
        services.AddScoped<IClientRepository, ClientRepository>();
        services.AddScoped<IUserRepository, UserRepository>();
        services.AddScoped<IRoleRepository, RoleRepository>();
        services.AddScoped<IRefreshTokenRepository, RefreshTokenRepository>();
        services.AddScoped<IUnitOfWork, UnitOfWork>();
        services.AddScoped<IProformRepository, ProformRepository>();
        services.AddScoped<IProformPdfService, QuestPdfProformPdfService>();
        services.AddScoped<AttachmentWriter>();
        services.AddScoped<IQuotationImageProcessor, ScannedImageProcessor>();
        services.Configure<ResendSettings>(configuration.GetSection("ResendSettings"));
        services.Configure<SecretProtectionSettings>(configuration.GetSection("SecretProtectionSettings"));
        services.Configure<SupabaseStorageSettings>(configuration.GetSection("SupabaseStorage"));
        services.AddHttpClient<ResendEmailService>();
        services.AddHttpClient<SupabaseFileStorageService>();
        services.AddScoped<IEmailService>(serviceProvider => serviceProvider.GetRequiredService<ResendEmailService>());
        services.AddScoped<ISecretProtector, AesGcmSecretProtector>();
        services.AddScoped<ISecretFingerprintService, HmacSecretFingerprintService>();
        services.AddScoped<ITokenHashService, Sha256TokenHashService>();
        services.Configure<PasswordResetSettings>(configuration.GetSection("PasswordResetSettings"));
        services.AddScoped<IPasswordResetTokenRepository, PasswordResetTokenRepository>();
        services.Configure<ProformShareSettings>(configuration.GetSection("ProformShareSettings"));
        services.AddScoped<IProformShareTokenRepository, ProformShareTokenRepository>();
        services.AddScoped<ICompanySettingsRepository, CompanySettingsRepository>();
        services.AddScoped<IFileStorageService>(serviceProvider => serviceProvider.GetRequiredService<SupabaseFileStorageService>());
        services.AddScoped<IStoredFileRepository, StoredFileRepository>();
        services.AddScoped<IAttachmentReviewService, AttachmentReviewService>();
        services.AddScoped<ICompanyTeamService, CompanyTeamService>();
        services.AddScoped<ICsrfTokenService, CsrfTokenService>();

        return services;
    }
}
