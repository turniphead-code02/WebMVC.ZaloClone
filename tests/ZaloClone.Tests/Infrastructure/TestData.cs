using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using ZaloClone.Infrastructure;
using ZaloClone.Models.Entities;

namespace ZaloClone.Tests.Infrastructure;

/// <summary>
/// Tạo dữ liệu riêng cho từng test (user mới, quan hệ bạn bè, chặn) để các test không ảnh hưởng nhau
/// và không làm bẩn dữ liệu mẫu (SeedData).
/// </summary>
public static class TestData
{
    public sealed record TestUser(Guid Id, string Email, string DisplayName);

    /// <summary>Tạo user mới mật khẩu <see cref="TestHelpers.Password"/>, không bị bắt đổi mật khẩu.</summary>
    public static async Task<TestUser> CreateUserAsync(ZaloAppFactory factory, string displayName = "Người Dùng Test")
    {
        var id = Guid.NewGuid();
        var email = $"test-{id:N}@zalo.local";
        using var scope = factory.Services.CreateScope();
        var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher<User>>();
        await factory.WithDbAsync(async db =>
        {
            var user = new User
            {
                Id = id,
                Email = email,
                DisplayName = displayName,
                Role = "User",
                SecurityStamp = Guid.NewGuid()
            };
            user.PasswordHash = hasher.HashPassword(user, TestHelpers.Password);
            db.Users.Add(user);
            await db.SaveChangesAsync();
        });
        return new TestUser(id, email, displayName);
    }

    public static Task MakeFriendsAsync(ZaloAppFactory factory, Guid a, Guid b) =>
        factory.WithDbAsync(async db =>
        {
            var (u1, u2) = UserPair.Order(a, b);
            db.Friendships.Add(new Friendship { UserId1 = u1, UserId2 = u2 });
            await db.SaveChangesAsync();
        });

    /// <summary>Gửi form POST kèm antiforgery token lấy từ <paramref name="tokenPage"/> (như các form Razor).</summary>
    public static async Task<HttpResponseMessage> PostFormWithTokenAsync(
        HttpClient client, string url, IEnumerable<KeyValuePair<string, string>> fields, string tokenPage = "/")
    {
        var token = await TestHelpers.GetAntiForgeryTokenAsync(client, tokenPage);
        var all = fields.Append(new KeyValuePair<string, string>("__RequestVerificationToken", token));
        return await client.PostAsync(url, new FormUrlEncodedContent(all));
    }

    public static IEnumerable<KeyValuePair<string, string>> Form(params (string Key, string Value)[] pairs) =>
        pairs.Select(p => new KeyValuePair<string, string>(p.Key, p.Value));
}
