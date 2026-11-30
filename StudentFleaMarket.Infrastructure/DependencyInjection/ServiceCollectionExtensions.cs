using FluentValidation;
using Microsoft.Extensions.DependencyInjection;
using StudentFleaMarket.Application.Common.Interfaces;
using StudentFleaMarket.Application.DTOs.Auth;
using StudentFleaMarket.Application.DTOs.Profile;
using StudentFleaMarket.Application.Services;
using StudentFleaMarket.Domain.Entities;
using StudentFleaMarket.Infrastructure.Repositories;
using StudentFleaMarket.Infrastructure.Services;

namespace StudentFleaMarket.Infrastructure.DependencyInjection;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddApplicationServices(this IServiceCollection services)
    {
        services.AddScoped<IAuthService, AuthService>();
        services.AddScoped<IProfileService, ProfileService>();
        services.AddScoped<IServiceAccountService, ServiceAccountService>();
        services.AddScoped<IItemService, ItemService>();
        services.AddScoped<IFavoriteService, FavoriteService>();
        services.AddScoped<ISellerService, SellerService>();
        services.AddScoped<IAdminUserService, AdminUserService>();
        services.AddScoped<IModeratorService, ModeratorService>();
        services.AddScoped<IExchangeRequestService, ExchangeRequestService>();
        services.AddScoped<ITransactionService, TransactionService>();
        services.AddScoped<IChatService, ChatService>();

        // ---------------------------------------- TRUST & MODERATION (Feature 5)
        services.AddScoped<ITrustService, TrustService>();
        services.AddScoped<IReviewService, ReviewService>();
        services.AddScoped<IReportService, ReportService>();
        services.AddScoped<IModerationService, ModerationService>();
        services.AddScoped<IItemModerationService, ItemModerationService>();
        services.AddScoped<ISupportService, SupportService>();
        services.AddScoped<ICategoryManagementService, CategoryManagementService>();

        services.AddScoped<IUserRepository, UserRepository>();
        services.AddScoped<IServiceAccountRepository, ServiceAccountRepository>();
        services.AddScoped<IItemRepository, ItemRepository>();
        services.AddScoped<ICategoryRepository, CategoryRepository>();
        services.AddScoped<IFavoriteRepository, FavoriteRepository>();
        services.AddScoped<IExchangeRequestRepository, ExchangeRequestRepository>();
        services.AddScoped<ITransactionRepository, TransactionRepository>();
        services.AddScoped<IPaymentRepository, PaymentRepository>();
        services.AddScoped<ITransactionConfirmationRepository, TransactionConfirmationRepository>();
        services.AddScoped<IChatRepository, ChatRepository>();
        services.AddScoped<IMessageRepository, MessageRepository>();
        services.AddScoped<ISupportRepository, SupportRepository>();
        services.AddScoped<IReviewRepository, ReviewRepository>();
        services.AddScoped<IReportRepository, ReportRepository>();
        services.AddScoped<IUserFollowRepository, UserFollowRepository>();
        services.AddScoped<IRepository<ApplicationUser>, EfRepository<ApplicationUser>>();
        services.AddScoped<IRepository<RefreshToken>, EfRepository<RefreshToken>>();
        services.AddScoped<IRepository<VerificationCode>, EfRepository<VerificationCode>>();
        services.AddScoped<IRepository<ServiceAccount>, EfRepository<ServiceAccount>>();

        services.AddSingleton<BackgroundEmailQueue>();
        services.AddScoped<IPasswordHasher, PasswordHasher>();
        services.AddScoped<IJwtTokenService, JwtTokenService>();
        services.AddScoped<IEmailSender, EmailSender>();
        services.AddScoped<IGoogleTokenVerifier, GoogleTokenVerifier>();
        services.AddScoped<IChatRealtimeNotifier, NoOpChatRealtimeNotifier>();

        // FluentValidation: tự động validate request DTO trong controller
        services.AddValidatorsFromAssemblyContaining<RegisterRequestDtoValidator>();
        services.AddValidatorsFromAssemblyContaining<UpdateProfileRequestDtoValidator>();

        return services;
    }
}
