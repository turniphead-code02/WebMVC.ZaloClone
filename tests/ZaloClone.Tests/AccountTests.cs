using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ZaloClone.Data;
using ZaloClone.Infrastructure;
using ZaloClone.Models.Entities;
using ZaloClone.Services;
using ZaloClone.Services.Account;
using ZaloClone.Services.Storage;
using ZaloClone.Tests.Infrastructure;
using static ZaloClone.Tests.Infrastructure.TestHelpers;

namespace ZaloClone.Tests;

[Collection(AppCollection.Name)]
public class AccountTests(ZaloAppFactory factory)
{
    [Fact(DisplayName = "ACC-05 Đăng nhập đúng email/mật khẩu thì vào trang chủ")]
    public async Task Login_ValidCredentials_RedirectsHome()
    {
        var client = factory.CreateNoRedirectClient();

        var response = await PostLoginAsync(client, "user1@zalo.local", Password);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/", response.Headers.Location?.OriginalString);
    }

    [Fact(DisplayName = "ACC-07 Sai mật khẩu thì ở lại trang đăng nhập và báo lỗi")]
    public async Task Login_WrongPassword_ShowsError()
    {
        var client = factory.CreateNoRedirectClient();

        var response = await PostLoginAsync(client, "user1@zalo.local", "SaiMatKhau!");
        var html = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("không chính xác", html);
    }

    [Fact(DisplayName = "ACC-11 ReturnUrl trỏ ra ngoài thì không chuyển hướng ra ngoài")]
    public async Task Login_ExternalReturnUrl_StaysLocal()
    {
        var client = factory.CreateNoRedirectClient();

        var response = await PostLoginAsync(client, "user1@zalo.local", Password, "https://evil.example.com");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/", response.Headers.Location?.OriginalString);
    }

    [Theory(DisplayName = "ACC-13 Chưa đăng nhập thì bị chuyển về trang đăng nhập")]
    [InlineData("/")]
    [InlineData("/Profile")]
    [InlineData("/Admin/Admin")]
    public async Task Anonymous_ProtectedPage_RedirectsToLogin(string url)
    {
        var client = factory.CreateNoRedirectClient();

        var response = await client.GetAsync(url);

        Assert.True(IsRedirectToLogin(response), $"{url} trả về {(int)response.StatusCode} {response.Headers.Location}");
    }

    [Fact(DisplayName = "ACC-14 User thường vào trang Admin thì bị từ chối")]
    public async Task User_AdminPage_AccessDenied()
    {
        var client = await LoginAsync(factory, "user1@zalo.local");

        var response = await client.GetAsync("/Admin/Admin");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Contains("/Account/AccessDenied", response.Headers.Location?.OriginalString);
    }

    [Fact(DisplayName = "ACC-21 QuickLogin không được hoạt động ngoài môi trường Development")]
    public async Task QuickLogin_OutsideDevelopment_IsRejected()
    {
        var client = factory.CreateNoRedirectClient();

        await client.GetAsync($"/Account/QuickLogin?userId={AdminId}");
        var adminPage = await client.GetAsync("/Admin/Admin");

        Assert.NotEqual(HttpStatusCode.OK, adminPage.StatusCode);
    }

    [Fact(DisplayName = "ACC-17 OTP đúng thì đặt lại mật khẩu thành công")]
    public async Task ResetPassword_CorrectOtp_Succeeds()
    {
        const string email = "user4@zalo.local";
        var otp = await RequestOtpAsync(email);

        var response = await SubmitResetAsync(email, otp);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Contains("/Account/Login", response.Headers.Location?.OriginalString);
    }

    [Fact(DisplayName = "ACC-19 OTP bị vô hiệu sau 5 lần nhập sai")]
    public async Task ResetPassword_AfterFiveWrongOtps_CorrectOtpIsRejected()
    {
        const string email = "user5@zalo.local";
        var otp = await RequestOtpAsync(email);
        var wrongOtp = otp == "000000" ? "111111" : "000000";

        for (var i = 0; i < 5; i++)
        {
            await SubmitResetAsync(email, wrongOtp);
        }
        var final = await SubmitResetAsync(email, otp);

        // Đặt lại thành công sẽ redirect về /Account/Login; mong đợi là bị từ chối (ở lại trang, 200).
        Assert.NotEqual(HttpStatusCode.Redirect, final.StatusCode);
    }

    [Fact(DisplayName = "ACC-22 Trang đăng ký không hiển thị 2 ô nhập mật khẩu")]
    public async Task Register_Page_DoesNotRenderPasswordInputs()
    {
        var client = factory.CreateClient();

        var response = await client.GetAsync("/Account/Register");
        var html = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.DoesNotContain("name=\"Password\"", html);
        Assert.DoesNotContain("name=\"ConfirmPassword\"", html);
        Assert.Contains("tự động tạo mật khẩu", html);
    }

    [Fact(DisplayName = "ACC-23 Đăng ký khi gửi email lỗi thì báo rõ và không tạo tài khoản dở dang")]
    public async Task Register_WhenEmailFails_ShowsErrorAndDoesNotCreateUser()
    {
        var client = factory.CreateNoRedirectClient();
        var token = await GetAntiForgeryTokenAsync(client, "/Account/Register");
        var email = $"fail-mail-{Guid.NewGuid():N}@zalo.local";

        var response = await client.PostAsync("/Account/Register", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["DisplayName"] = "Người Dùng Lỗi Mail",
            ["DateOfBirth"] = "2004-05-10",
            ["Email"] = email,
            ["__RequestVerificationToken"] = token
        }));
        var html = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("Tài khoản chưa được tạo", html);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.False(await db.Users.AnyAsync(u => u.Email == email));
    }

    [Fact(DisplayName = "ACC-24 Đăng ký thành công tự sinh mật khẩu, gửi mail và bắt buộc đổi mật khẩu")]
    public async Task RegisterAsync_WhenEmailSucceeds_GeneratesPasswordSendsMailAndRequiresPasswordChange()
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var passwordHasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher<User>>();
        var fileStorageService = scope.ServiceProvider.GetRequiredService<IFileStorageService>();
        var env = scope.ServiceProvider.GetRequiredService<IWebHostEnvironment>();
        var fakeEmail = new FakeEmailSender();

        var service = new AccountService(db, passwordHasher, fileStorageService, env, fakeEmail);
        var email = $"auto-pwd-{Guid.NewGuid():N}@zalo.local";

        var result = await service.RegisterAsync(new RegisterViewModel
        {
            DisplayName = "Người Dùng Tự Sinh Mật Khẩu",
            Email = email,
            DateOfBirth = new DateTime(2004, 5, 10)
        });

        Assert.True(result.Success, result.Message);
        Assert.NotNull(result.Data);
        Assert.True(result.Data!.MustChangePassword);
        Assert.Equal(email, fakeEmail.LastToEmail);
        Assert.True(fakeEmail.LastContainsSensitiveSecret);

        var match = Regex.Match(fakeEmail.LastHtmlBody, @"<strong style='font-size:18px;color:#0068ff;'>(.*?)</strong>");
        Assert.True(match.Success, "Không tìm thấy mật khẩu tạm thời trong nội dung email");

        var generatedPassword = WebUtility.HtmlDecode(match.Groups[1].Value);
        var (isValidPolicy, _) = PasswordPolicy.Validate(generatedPassword);
        Assert.True(isValidPolicy);

        var client = factory.CreateNoRedirectClient();
        var loginResponse = await PostLoginAsync(client, email, generatedPassword);
        Assert.Equal(HttpStatusCode.Redirect, loginResponse.StatusCode);
        Assert.Contains("/Profile/ChangePassword", loginResponse.Headers.Location?.OriginalString);
    }

    [Fact(DisplayName = "ACC-25 Tài khoản phải đổi mật khẩu thì gõ thẳng URL vẫn bị chuyển về Đổi mật khẩu")]
    public async Task MustChangePassword_DirectUrl_RedirectsToChangePassword()
    {
        var client = await LoginAsync(factory, "user3@zalo.local");
        await factory.WithDbAsync(async db =>
        {
            var user = await db.Users.SingleAsync(u => u.Id == User3Id);
            user.MustChangePassword = true;
            await db.SaveChangesAsync();
        });

        try
        {
            foreach (var url in new[] { "/", "/Profile", "/Friend/List" })
            {
                var response = await client.GetAsync(url);
                Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
                Assert.Contains("/Profile/ChangePassword", response.Headers.Location?.OriginalString);
            }

            var changePage = await client.GetAsync("/Profile/ChangePassword");
            Assert.Equal(HttpStatusCode.OK, changePage.StatusCode);
        }
        finally
        {
            await factory.WithDbAsync(async db =>
            {
                var user = await db.Users.SingleAsync(u => u.Id == User3Id);
                user.MustChangePassword = false;
                await db.SaveChangesAsync();
            });
        }
    }

    [Fact(DisplayName = "ACC-26 Đặt lại mật khẩu bằng OTP không được dùng lại mật khẩu hiện tại")]
    public async Task ResetPassword_SameAsCurrent_IsRejected()
    {
        const string email = "user2@zalo.local";
        var otp = await RequestOtpAsync(email);

        var response = await SubmitResetAsync(email, otp, Password);

        Assert.NotEqual(HttpStatusCode.Redirect, response.StatusCode);
    }

    private async Task<string> RequestOtpAsync(string email)
    {
        var client = factory.CreateClient();
        var token = await GetAntiForgeryTokenAsync(client, "/Account/ForgotPassword");
        var resetPage = await client.PostAsync("/Account/ForgotPassword", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["EmailOrPhone"] = email,
            ["__RequestVerificationToken"] = token
        }));
        var resetHtml = WebUtility.HtmlDecode(await resetPage.Content.ReadAsStringAsync());
        var otpMatch = Regex.Match(resetHtml, @"là: (\d{6})");
        Assert.True(otpMatch.Success, "Không đọc được OTP trên trang Đặt lại mật khẩu");
        return otpMatch.Groups[1].Value;
    }

    private async Task<HttpResponseMessage> SubmitResetAsync(string email, string otp, string newPassword = "MatKhau@Moi2026")
    {
        var client = factory.CreateNoRedirectClient();
        var token = await GetAntiForgeryTokenAsync(client, $"/Account/ResetPassword?email={email}");
        return await client.PostAsync("/Account/ResetPassword", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Email"] = email,
            ["OtpCode"] = otp,
            ["NewPassword"] = newPassword,
            ["ConfirmNewPassword"] = newPassword,
            ["__RequestVerificationToken"] = token
        }));
    }

    [Fact(DisplayName = "ACC-27 Máy dev chưa cấu hình SMTP vẫn đăng ký được và hiện mật khẩu tạm thời")]
    public async Task RegisterAsync_DevelopmentWithoutSmtp_CreatesUserAndShowsPassword()
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var passwordHasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher<User>>();
        var fileStorageService = scope.ServiceProvider.GetRequiredService<IFileStorageService>();
        var env = scope.ServiceProvider.GetRequiredService<IWebHostEnvironment>();
        var originalEnvironment = env.EnvironmentName;
        env.EnvironmentName = "Development";
        try
        {
            var service = new AccountService(db, passwordHasher, fileStorageService, env, new FakeEmailSender { Result = false });
            var email = $"dev-no-smtp-{Guid.NewGuid():N}@zalo.local";

            var result = await service.RegisterAsync(new RegisterViewModel { DisplayName = "Người Dùng Dev", Email = email });

            Assert.True(result.Success, result.Message);
            Assert.Contains("Mật khẩu tạm thời", result.Message);
            Assert.True(await db.Users.AnyAsync(u => u.Email == email && u.MustChangePassword));
        }
        finally
        {
            env.EnvironmentName = originalEnvironment;
        }
    }

    [Fact(DisplayName = "PRF-01 Xem hồ sơ người khác ẩn Email/SĐT cá nhân và form chỉnh sửa")]
    public async Task Profile_ViewingOtherUser_HidesPrivateInfoAndEditForms()
    {
        var viewer = await TestData.CreateUserAsync(factory);
        var target = await TestData.CreateUserAsync(factory, "Người Được Xem");
        var client = await LoginAsync(factory, viewer.Email);

        var response = await client.GetAsync($"/Profile?id={target.Id}");
        var html = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains(target.DisplayName, html);
        Assert.DoesNotContain(target.Email, html);
        Assert.DoesNotContain("/Profile/EditProfile", html);
    }

    [Fact(DisplayName = "PRF-02 Mở nhóm chat hiển thị link /Profile?id=... trên avatar tin nhắn và danh sách thành viên")]
    public async Task GroupChat_RendersClickableProfileLinksForMembersAndMessages()
    {
        var owner = await TestData.CreateUserAsync(factory, "Trưởng Nhóm Profile");
        var member1 = await TestData.CreateUserAsync(factory, "Thành Viên Profile 1");
        var member2 = await TestData.CreateUserAsync(factory, "Thành Viên Profile 2");
        await TestData.MakeFriendsAsync(factory, owner.Id, member1.Id);
        await TestData.MakeFriendsAsync(factory, owner.Id, member2.Id);

        var ownerClient = await LoginAsync(factory, owner.Email);
        var createRes = await TestData.PostFormWithTokenAsync(ownerClient, "/Group/Create",
        [
            new("Title", "Nhóm Xem Hồ Sơ"),
            new("MemberIds", member1.Id.ToString()),
            new("MemberIds", member2.Id.ToString())
        ]);
        using var createJson = System.Text.Json.JsonDocument.Parse(await createRes.Content.ReadAsStringAsync());
        Assert.True(createJson.RootElement.GetProperty("success").GetBoolean());
        var groupId = createJson.RootElement.GetProperty("data").GetProperty("id").GetGuid();

        var member1Client = await LoginAsync(factory, member1.Email);
        var sendRes = await PostJsonWithTokenAsync(member1Client, "/Chat/SendMessage", new
        {
            conversationId = groupId,
            content = "Xin chào cả nhóm"
        });
        Assert.Equal(HttpStatusCode.OK, sendRes.StatusCode);

        var homeResponse = await ownerClient.GetAsync($"/?conversationId={groupId}");
        var html = WebUtility.HtmlDecode(await homeResponse.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.OK, homeResponse.StatusCode);
        var expectedHref = $"/Profile?id={member1.Id}";
        Assert.Contains($"href=\"{expectedHref}\" class=\"msg-avatar profile-link-avatar\"", html);
        Assert.Contains($"href=\"{expectedHref}\" class=\"msg-sender-name profile-link-name\"", html);
        Assert.Contains($"href=\"{expectedHref}\" class=\"d-flex align-items-center gap-2 min-width-0 flex-grow-1 text-decoration-none member-profile-link\"", html);

        var profileRes = await ownerClient.GetAsync(expectedHref);
        var profileHtml = WebUtility.HtmlDecode(await profileRes.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.OK, profileRes.StatusCode);
        Assert.Contains(member1.DisplayName, profileHtml);
    }

    private sealed class FakeEmailSender : IEmailSender
    {
        public bool Result { get; init; } = true;
        public string LastToEmail { get; private set; } = string.Empty;
        public string LastHtmlBody { get; private set; } = string.Empty;
        public bool LastContainsSensitiveSecret { get; private set; }

        public Task<bool> SendEmailAsync(
            string toEmail,
            string subject,
            string htmlBody,
            bool containsSensitiveSecret = false,
            CancellationToken cancellationToken = default)
        {
            LastToEmail = toEmail;
            LastHtmlBody = htmlBody;
            LastContainsSensitiveSecret = containsSensitiveSecret;
            return Task.FromResult(Result);
        }
    }
}
