using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using ZaloClone.Data;
using ZaloClone.Hubs;
using ZaloClone.Infrastructure;
using ZaloClone.Models.Entities;
using ZaloClone.Services;
using ZaloClone.Services.Account;
using ZaloClone.Services.Admin;
using ZaloClone.Services.Chat;
using ZaloClone.Services.Friend;
using ZaloClone.Services.Group;
using ZaloClone.Services.Storage;

var builder = WebApplication.CreateBuilder(args);

// 1. Cấu hình Database (PostgreSQL + Snake Case), hỗ trợ cả ConnectionStrings:Default và DATABASE_URL (Render/Railway)
var connectionString = builder.Configuration.GetConnectionString("Default");
if (string.IsNullOrWhiteSpace(connectionString))
{
    var databaseUrl = Environment.GetEnvironmentVariable("DATABASE_URL");
    if (!string.IsNullOrWhiteSpace(databaseUrl) &&
        (databaseUrl.StartsWith("postgres://", StringComparison.OrdinalIgnoreCase) ||
         databaseUrl.StartsWith("postgresql://", StringComparison.OrdinalIgnoreCase)))
    {
        var uri = new Uri(databaseUrl);
        var userInfo = uri.UserInfo.Split(':', 2);
        var dbPort = uri.Port > 0 ? uri.Port : 5432;
        var dbName = uri.AbsolutePath.TrimStart('/');
        connectionString =
            $"Host={uri.Host};Port={dbPort};Database={dbName};Username={Uri.UnescapeDataString(userInfo[0])};Password={Uri.UnescapeDataString(userInfo.Length > 1 ? userInfo[1] : "")};SSL Mode=Prefer;Trust Server Certificate=true";
    }
    else if (builder.Environment.IsDevelopment())
    {
        connectionString = "Host=localhost;Port=5432;Database=ZaloCloneDb;Username=postgres;Password=YourSecurePassword2026";
    }
    else
    {
        throw new InvalidOperationException("ConnectionStrings:Default hoặc DATABASE_URL chưa được cấu hình.");
    }
}

builder.Services.AddDbContext<AppDbContext>(options =>
{
    options.UseNpgsql(connectionString)
           .UseSnakeCaseNamingConvention();
});

// 2. Cấu hình Cookie Authentication
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.Cookie.Name = "ZaloClone.Auth";
        options.LoginPath = "/Account/Login";
        options.LogoutPath = "/Account/Logout";
        options.AccessDeniedPath = "/Account/AccessDenied";
        options.ExpireTimeSpan = TimeSpan.FromDays(7);
        options.SlidingExpiration = true;

        // Kiểm tra tài khoản bị khóa / đổi mật khẩu mỗi request
        options.Events.OnValidatePrincipal = async context =>
        {
            var userId = context.Principal?.GetUserId() ?? Guid.Empty;
            if (userId == Guid.Empty)
            {
                context.RejectPrincipal();
                await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
                return;
            }

            var dbContext = context.HttpContext.RequestServices.GetRequiredService<AppDbContext>();
            var user = await dbContext.Users
                .AsNoTracking()
                .Where(u => u.Id == userId)
                .Select(u => new { u.IsLocked, u.IsDeleted, u.SecurityStamp })
                .FirstOrDefaultAsync();

            if (user == null || user.IsDeleted || user.IsLocked)
            {
                context.RejectPrincipal();
                await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
                return;
            }

            var claimStamp = context.Principal?.FindFirstValue("SecurityStamp");
            if (string.IsNullOrEmpty(claimStamp) || !string.Equals(claimStamp, user.SecurityStamp.ToString(), StringComparison.OrdinalIgnoreCase))
            {
                context.RejectPrincipal();
                await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            }
        };
    });

builder.Services.AddAuthorization();

// 3. Đăng ký Services dùng chung
builder.Services.AddScoped<IPasswordHasher<User>, PasswordHasher<User>>();
builder.Services.AddScoped<IFileStorageService, LocalFileStorageService>();
builder.Services.AddHttpClient("EmailHttp");
builder.Services.AddScoped<IEmailSender, SmtpEmailSender>();

// Cặp 1: Dịch vụ tài khoản & trang cá nhân
builder.Services.AddScoped<IAccountService, AccountService>();

// Cặp 2: Dịch vụ bạn bè & lời mời kết bạn
builder.Services.AddScoped<IFriendRequestService, FriendRequestService>();

// Cặp 3: Dịch vụ chat thời gian thực & tệp đính kèm
builder.Services.AddScoped<IChatService, ChatService>();

// Cặp 4: Dịch vụ quản trị Admin & Chat nhóm
builder.Services.AddScoped<IAdminService, AdminService>();
builder.Services.AddScoped<IGroupService, GroupService>();

// 4. SignalR Real-time
builder.Services.AddSignalR();

// 5. Rate Limiting chống brute-force + MVC Views & Controllers + Giới hạn upload file 55 MB
// Cho phép chỉnh qua cấu hình (mặc định 60 lần/phút); bộ test tự động nâng lên để không bị 429
var authPermitLimit = builder.Configuration.GetValue("RateLimiting:AuthPermitLimit", 60);
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy("AuthPolicy", context =>
        System.Threading.RateLimiting.RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            factory: _ => new System.Threading.RateLimiting.FixedWindowRateLimiterOptions
            {
                PermitLimit = authPermitLimit,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            }));
});
builder.Services.Configure<Microsoft.AspNetCore.Http.Features.FormOptions>(options =>
{
    options.MultipartBodyLengthLimit = 55L * 1024 * 1024;
});
builder.WebHost.ConfigureKestrel(options =>
{
    options.Limits.MaxRequestBodySize = 55L * 1024 * 1024;
});
builder.Services.AddControllersWithViews(options =>
{
    // Issue #13: tài khoản có MustChangePassword bị chặn mọi trang cho tới khi đổi mật khẩu
    options.Filters.Add<ForcePasswordChangeFilter>();
});

var app = builder.Build();

// Tự động Seed Data khi ở môi trường Development
if (app.Environment.IsDevelopment())
{
    try
    {
        await SeedData.InitializeAsync(app.Services);
        var sampleDir = Path.Combine(app.Environment.ContentRootPath, "App_Data", "uploads", "samples");
        Directory.CreateDirectory(sampleDir);
        var sampleFiles = new[]
        {
            ("DacTa_KienTruc_ZaloClone.pdf", "%PDF-1.4\n% ZaloClone Architecture Spec Sample\n"),
            ("ThietKe_UI_ZaloWeb.png", "PNG Sample Placeholder - ZaloClone UI\n"),
            ("HuongDan_CaiDat_MoiTruong.docx", "ZaloClone Environment Setup Guide\n"),
            ("SourceCode_Config_Docker.zip", "ZaloClone Docker Config Archive\n")
        };
        foreach (var (name, content) in sampleFiles)
        {
            var path = Path.Combine(sampleDir, name);
            if (!File.Exists(path))
            {
                await File.WriteAllTextAsync(path, content);
            }
        }
    }
    catch (Exception ex)
    {
        app.Logger.LogWarning(ex, "Không thể seed dữ liệu khởi tạo (có thể chưa chạy migration)");
    }
}
else
{
    // Tự động chạy Migration khi deploy lên Render / Railway
    if (app.Environment.IsProduction())
    {
        try
        {
            using var scope = app.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await db.Database.MigrateAsync();
        }
        catch (Exception ex)
        {
            app.Logger.LogError(ex, "Lỗi khi chạy Migration tự động lúc khởi động.");
        }
    }

    app.UseExceptionHandler("/Home/Error");
    app.UseHsts();
}

var forwardedOptions = new ForwardedHeadersOptions
{
    ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto
};
forwardedOptions.KnownIPNetworks.Clear();
forwardedOptions.KnownProxies.Clear();
app.UseForwardedHeaders(forwardedOptions);
if (app.Environment.IsDevelopment())
{
    app.UseHttpsRedirection();
}
app.Use(async (context, next) =>
{
    context.Response.Headers["X-Content-Type-Options"] = "nosniff";
    context.Response.Headers["X-Frame-Options"] = "SAMEORIGIN";
    context.Response.Headers["Referrer-Policy"] = "strict-origin-when-cross-origin";
    await next();
});
app.UseStaticFiles(); // Đảm bảo phục vụ file upload avatar/nhóm trong wwwroot/uploads
app.UseRouting();
app.UseRateLimiter();

app.UseAuthentication();
app.UseAuthorization();

app.MapStaticAssets();

app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Home}/{action=Index}/{id?}")
    .WithStaticAssets();

// Health check cho Render / Railway
app.MapGet("/health", () => Results.Ok("OK")).AllowAnonymous();

// Phục vụ ảnh public (avatar, cover, ảnh nhóm) lưu bền vững trong PostgreSQL (Render Free không có persistent disk)
app.MapGet("/uploads/{**path}", async (string path, IFileStorageService storage, HttpContext ctx, CancellationToken ct) =>
{
    var normalized = (path ?? string.Empty).Replace('\\', '/').TrimStart('/');
    if (string.IsNullOrWhiteSpace(normalized) || normalized.Contains("..", StringComparison.Ordinal))
    {
        return Results.NotFound();
    }

    var storageKey = $"uploads/{normalized}";
    bool isAllowedPublicPrefix =
        storageKey.StartsWith("uploads/avatars/", StringComparison.OrdinalIgnoreCase) ||
        storageKey.StartsWith("uploads/groups/", StringComparison.OrdinalIgnoreCase) ||
        storageKey.StartsWith("uploads/covers/", StringComparison.OrdinalIgnoreCase);
    if (!isAllowedPublicPrefix)
    {
        return Results.NotFound();
    }

    var file = await storage.ReadFileAsync(storageKey, ct);
    if (file == null)
    {
        return Results.NotFound();
    }

    bool isSafeImage =
        file.ContentType.Equals("image/jpeg", StringComparison.OrdinalIgnoreCase) ||
        file.ContentType.Equals("image/png", StringComparison.OrdinalIgnoreCase) ||
        file.ContentType.Equals("image/webp", StringComparison.OrdinalIgnoreCase) ||
        file.ContentType.Equals("image/gif", StringComparison.OrdinalIgnoreCase);
    if (!isSafeImage)
    {
        return Results.NotFound();
    }

    ctx.Response.Headers.CacheControl = "public, max-age=604800";
    return Results.File(file.Data, file.ContentType);
}).AllowAnonymous();

// Endpoint SignalR
app.MapHub<ChatHub>("/chathub");
app.MapHub<ChatHub>("/hubs/chat");

app.Run();
