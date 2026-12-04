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
}
