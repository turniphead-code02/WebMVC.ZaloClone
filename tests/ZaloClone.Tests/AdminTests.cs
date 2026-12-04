using System.Net;
using Microsoft.EntityFrameworkCore;
using ZaloClone.Tests.Infrastructure;
using static ZaloClone.Tests.Infrastructure.TestData;
using static ZaloClone.Tests.Infrastructure.TestHelpers;

namespace ZaloClone.Tests;

[Collection(AppCollection.Name)]
public class AdminTests(ZaloAppFactory factory)
{
    private const string AdminEmail = "admin@zalo.local";

    private Task<HttpResponseMessage> AdminPostAsync(HttpClient adminClient, string action, Guid userId) =>
        PostFormWithTokenAsync(adminClient, $"/Admin/{action}", Form(("userId", userId.ToString())), tokenPage: "/Admin/Admin");

    [Theory(DisplayName = "ADM-01 User thường không vào được các trang Admin")]
    [InlineData("/Admin/Admin")]
    [InlineData("/Admin/ManageGroups")]
    public async Task User_AdminPages_AccessDenied(string url)
    {
        var user = await CreateUserAsync(factory);
        var client = await LoginAsync(factory, user.Email);

        var response = await client.GetAsync(url);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Contains("/Account/AccessDenied", response.Headers.Location?.OriginalString);
    }

    [Fact(DisplayName = "ADM-02 User thường gọi ToggleLock thì bị chặn, tài khoản không đổi")]
    public async Task User_CannotCallToggleLock()
    {
        var attacker = await CreateUserAsync(factory);
        var victim = await CreateUserAsync(factory);
        var client = await LoginAsync(factory, attacker.Email);

        var response = await PostFormWithTokenAsync(client, "/Admin/ToggleLock", Form(("userId", victim.Id.ToString())));

        Assert.NotEqual(HttpStatusCode.OK, response.StatusCode);
        await factory.WithDbAsync(async db =>
            Assert.False((await db.Users.SingleAsync(u => u.Id == victim.Id)).IsLocked));
    }

    [Fact(DisplayName = "ADM-03 Admin khóa tài khoản: đang đăng nhập bị đẩy ra, đăng nhập lại bị từ chối; mở khóa thì vào lại được")]
    public async Task Admin_LockAndUnlock()
    {
        var user = await CreateUserAsync(factory);
        var userClient = await LoginAsync(factory, user.Email);
        var adminClient = await LoginAsync(factory, AdminEmail);

        await AdminPostAsync(adminClient, "ToggleLock", user.Id);
        var sessionAfterLock = await userClient.GetAsync("/");
        var loginWhileLocked = await PostLoginAsync(factory.CreateNoRedirectClient(), user.Email, Password);
        await AdminPostAsync(adminClient, "ToggleLock", user.Id);
        var loginAfterUnlock = await PostLoginAsync(factory.CreateNoRedirectClient(), user.Email, Password);

        Assert.True(IsRedirectToLogin(sessionAfterLock));
        Assert.Equal(HttpStatusCode.OK, loginWhileLocked.StatusCode); // ở lại trang đăng nhập kèm thông báo
        Assert.Equal(HttpStatusCode.Redirect, loginAfterUnlock.StatusCode);
    }

    [Fact(DisplayName = "ADM-04 Admin xóa mềm thì không đăng nhập được; khôi phục thì vào lại được")]
    public async Task Admin_SoftDeleteAndRestore()
    {
        var user = await CreateUserAsync(factory);
        var adminClient = await LoginAsync(factory, AdminEmail);

        var toggle = await AdminPostAsync(adminClient, "ToggleDelete", user.Id);
        bool deletedFlag = false;
        await factory.WithDbAsync(async db => deletedFlag = (await db.Users.SingleAsync(u => u.Id == user.Id)).IsDeleted);
        Assert.True(deletedFlag, $"ToggleDelete trả {(int)toggle.StatusCode} {toggle.Headers.Location}");
        var loginWhileDeleted = await PostLoginAsync(factory.CreateNoRedirectClient(), user.Email, Password);
        Assert.True(loginWhileDeleted.StatusCode == HttpStatusCode.OK, $"login khi đã xóa → {loginWhileDeleted.Headers.Location}");
        await AdminPostAsync(adminClient, "ToggleDelete", user.Id);
        var loginAfterRestore = await PostLoginAsync(factory.CreateNoRedirectClient(), user.Email, Password);

        Assert.Equal(HttpStatusCode.OK, loginWhileDeleted.StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, loginAfterRestore.StatusCode);
        await factory.WithDbAsync(async db =>
            Assert.True(await db.Users.AnyAsync(u => u.Id == user.Id))); // xóa mềm: dữ liệu vẫn còn
    }

    [Fact(DisplayName = "ADM-05 Admin không khóa được tài khoản Admin khác")]
    public async Task Admin_CannotLockAnotherAdmin()
    {
        var otherAdmin = await CreateUserAsync(factory, "Admin Phụ");
        await factory.WithDbAsync(async db =>
        {
            (await db.Users.SingleAsync(u => u.Id == otherAdmin.Id)).Role = "Admin";
            await db.SaveChangesAsync();
        });
        var adminClient = await LoginAsync(factory, AdminEmail);

        await AdminPostAsync(adminClient, "ToggleLock", otherAdmin.Id);

        await factory.WithDbAsync(async db =>
            Assert.False((await db.Users.SingleAsync(u => u.Id == otherAdmin.Id)).IsLocked));
    }

    [Fact(DisplayName = "ADM-06 Trang Quản lý nhóm liệt kê nhóm đang hoạt động")]
    public async Task Admin_ManageGroups_ListsGroups()
    {
        var adminClient = await LoginAsync(factory, AdminEmail);

        var response = await adminClient.GetAsync("/Admin/ManageGroups");
        var html = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("Nhóm Đồ Án Zalo Clone", html);
    }

    [Fact(DisplayName = "ADM-07 Nhóm đã giải tán hiển thị đúng trạng thái Không hoạt động ở ManageGroups")]
    public async Task Admin_ManageGroups_DisbandedGroup_AppearsInactive()
    {
        var a = await CreateUserAsync(factory);
        var b = await CreateUserAsync(factory);
        var c = await CreateUserAsync(factory);
        await MakeFriendsAsync(factory, a.Id, b.Id);
        await MakeFriendsAsync(factory, a.Id, c.Id);
        var ownerClient = await LoginAsync(factory, a.Email);
        var groupTitle = $"Nhóm Giải Tán {Guid.NewGuid():N}";
        var createResp = await PostFormWithTokenAsync(ownerClient, "/Group/Create", new[]
        {
            new KeyValuePair<string, string>("Title", groupTitle),
            new KeyValuePair<string, string>("MemberIds", b.Id.ToString()),
            new KeyValuePair<string, string>("MemberIds", c.Id.ToString())
        });
        var createdJson = System.Text.Json.JsonDocument.Parse(await createResp.Content.ReadAsStringAsync()).RootElement;
        var groupId = createdJson.GetProperty("data").GetProperty("id").GetGuid();

        await PostJsonWithTokenAsync(ownerClient, "/Group/Disband", new { groupId });

        var adminClient = await LoginAsync(factory, AdminEmail);
        var inactiveResp = await adminClient.GetAsync($"/Admin/ManageGroups?searchGroup={Uri.EscapeDataString(groupTitle)}&groupStatusFilter=Inactive");
        var html = WebUtility.HtmlDecode(await inactiveResp.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.OK, inactiveResp.StatusCode);
        Assert.Contains(groupTitle, html);
        Assert.Contains("Không hoạt động", html);
    }

    [Fact(DisplayName = "ADM-08 Khôi phục user trùng email đang hoạt động không bị lỗi 500")]
    public async Task Admin_ToggleDelete_RestoreWithDuplicateEmail_DoesNotCrash500()
    {
        var victim = await CreateUserAsync(factory);
        var adminClient = await LoginAsync(factory, AdminEmail);

        await AdminPostAsync(adminClient, "ToggleDelete", victim.Id);

        // Tạo một tài khoản mới dùng lại đúng email của user vừa xóa mềm
        await factory.WithDbAsync(async db =>
        {
            db.Users.Add(new ZaloClone.Models.Entities.User
            {
                Id = Guid.NewGuid(),
                Email = victim.Email,
                DisplayName = "Người Dùng Mới Trùng Email",
                PasswordHash = "hash",
                SecurityStamp = Guid.NewGuid(),
                Role = "User"
            });
            await db.SaveChangesAsync();
        });

        var restoreResp = await AdminPostAsync(adminClient, "ToggleDelete", victim.Id);

        Assert.Equal(HttpStatusCode.Redirect, restoreResp.StatusCode);
        await factory.WithDbAsync(async db =>
            Assert.True((await db.Users.SingleAsync(u => u.Id == victim.Id)).IsDeleted));
    }
}
