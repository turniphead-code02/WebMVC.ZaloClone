using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using ZaloClone.Tests.Infrastructure;
using static ZaloClone.Tests.Infrastructure.TestHelpers;

namespace ZaloClone.Tests;

[Collection(AppCollection.Name)]
public class StoragePersistenceTests(ZaloAppFactory factory)
{
    private static readonly byte[] TinyPng =
        Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+a8b8AAAAASUVORK5CYII=");

    [Fact(DisplayName = "STO-01 Avatar và Cover lưu vào PostgreSQL, phục vụ qua /uploads/... và xóa sạch khi user xóa")]
    public async Task AvatarAndCover_PersistInDatabase_AndServeOverPublicEndpoint()
    {
        var user = await TestData.CreateUserAsync(factory, "User DB Storage");
        var client = await LoginAsync(factory, user.Email);

        // 1. Upload Avatar PNG
        var token = await GetAntiForgeryTokenAsync(client, "/Profile");
        using (var avatarForm = new MultipartFormDataContent())
        {
            avatarForm.Add(new StringContent(token), "__RequestVerificationToken");
            var fileContent = new ByteArrayContent(TinyPng);
            fileContent.Headers.ContentType = new MediaTypeHeaderValue("image/png");
            avatarForm.Add(fileContent, "avatarFile", "avatar.png");

            var avatarPost = await client.PostAsync("/Profile/UpdateAvatar", avatarForm);
            Assert.Equal(HttpStatusCode.Redirect, avatarPost.StatusCode);
        }

        // 2. Upload Cover PNG
        token = await GetAntiForgeryTokenAsync(client, "/Profile");
        using (var coverForm = new MultipartFormDataContent())
        {
            coverForm.Add(new StringContent(token), "__RequestVerificationToken");
            var fileContent = new ByteArrayContent(TinyPng);
            fileContent.Headers.ContentType = new MediaTypeHeaderValue("image/png");
            coverForm.Add(fileContent, "coverFile", "cover.png");

            var coverPost = await client.PostAsync("/Profile/UpdateCover", coverForm);
            Assert.Equal(HttpStatusCode.Redirect, coverPost.StatusCode);
        }

        string? avatarUrl = null;
        string coverKey = $"uploads/covers/cover_{user.Id:N}.png";
        await factory.WithDbAsync(async db =>
        {
            var dbUser = await db.Users.AsNoTracking().SingleAsync(u => u.Id == user.Id);
            avatarUrl = dbUser.AvatarUrl;
            Assert.False(string.IsNullOrWhiteSpace(avatarUrl));
            Assert.StartsWith("/uploads/avatars/", avatarUrl);

            var avatarKey = avatarUrl!.TrimStart('/');
            Assert.True(await db.StoredFiles.AnyAsync(f => f.StorageKey == avatarKey && f.ContentType == "image/png"));
            Assert.True(await db.StoredFiles.AnyAsync(f => f.StorageKey == coverKey && f.ContentType == "image/png"));
        });

        // 3. Anonymous or authenticated GET to /uploads/avatars/... and /uploads/covers/... returns exact PNG bytes
        var anonClient = factory.CreateNoRedirectClient();
        var getAvatar = await anonClient.GetAsync(avatarUrl);
        Assert.Equal(HttpStatusCode.OK, getAvatar.StatusCode);
        Assert.Equal("image/png", getAvatar.Content.Headers.ContentType?.MediaType);
        Assert.Equal(TinyPng, await getAvatar.Content.ReadAsByteArrayAsync());

        var getCover = await anonClient.GetAsync($"/{coverKey}");
        Assert.Equal(HttpStatusCode.OK, getCover.StatusCode);
        Assert.Equal("image/png", getCover.Content.Headers.ContentType?.MediaType);
        Assert.Equal(TinyPng, await getCover.Content.ReadAsByteArrayAsync());

        // 4. Delete Avatar and Cover -> removed from PostgreSQL and returns 404
        var delAvatarResp = await TestData.PostFormWithTokenAsync(client, "/Profile/DeleteAvatar", [], "/Profile");
        Assert.Equal(HttpStatusCode.Redirect, delAvatarResp.StatusCode);
        var delCoverResp = await TestData.PostFormWithTokenAsync(client, "/Profile/DeleteCover", [], "/Profile");
        Assert.Equal(HttpStatusCode.Redirect, delCoverResp.StatusCode);

        await factory.WithDbAsync(async db =>
        {
            var avatarKey = avatarUrl!.TrimStart('/');
            Assert.False(await db.StoredFiles.AnyAsync(f => f.StorageKey == avatarKey));
            Assert.False(await db.StoredFiles.AnyAsync(f => f.StorageKey == coverKey));
        });

        Assert.Equal(HttpStatusCode.NotFound, (await anonClient.GetAsync(avatarUrl)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await anonClient.GetAsync($"/{coverKey}")).StatusCode);
    }

    [Fact(DisplayName = "STO-02 Ảnh gửi trong chat lưu trong PostgreSQL, chỉ thành viên xem được và không lộ qua /uploads/")]
    public async Task ChatImage_PersistsInDatabase_AndCannotBypassAuthViaUploadsEndpoint()
    {
        var u1 = await TestData.CreateUserAsync(factory, "Chat DB Sender");
        var u2 = await TestData.CreateUserAsync(factory, "Chat DB Receiver");
        await TestData.MakeFriendsAsync(factory, u1.Id, u2.Id);

        var c1 = await LoginAsync(factory, u1.Email);
        var startResp = await TestData.PostFormWithTokenAsync(c1, "/Friend/StartChat", TestData.Form(("friendId", u2.Id.ToString())));
        Assert.True(startResp.IsSuccessStatusCode);
        var (p1, p2) = ZaloClone.Infrastructure.UserPair.Order(u1.Id, u2.Id);
        Guid convId = Guid.Empty;
        await factory.WithDbAsync(async db =>
            convId = (await db.DirectConversations.SingleAsync(d => d.UserId1 == p1 && d.UserId2 == p2)).ConversationId);

        var token = await GetAntiForgeryTokenAsync(c1, $"/?conversationId={convId}");
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent(convId.ToString()), "conversationId");
        var fileContent = new ByteArrayContent(TinyPng);
        fileContent.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        form.Add(fileContent, "file", "chat-db.png");

        using var uploadReq = new HttpRequestMessage(HttpMethod.Post, "/Chat/UploadFile") { Content = form };
        uploadReq.Headers.Add("RequestVerificationToken", token);
        var uploadResp = await c1.SendAsync(uploadReq);
        Assert.True(uploadResp.IsSuccessStatusCode);

        var attJson = await c1.GetFromJsonAsync<JsonElement>($"/Chat/Attachments?conversationId={convId}");
        var attachmentId = attJson.GetProperty("data")[0].GetProperty("id").GetGuid();

        string? storageKey = null;
        await factory.WithDbAsync(async db =>
        {
            var att = await db.MessageAttachments.AsNoTracking().SingleAsync(a => a.Id == attachmentId);
            storageKey = att.StorageKey;
            Assert.StartsWith("private/chat-images/", storageKey);
            Assert.True(await db.StoredFiles.AnyAsync(f => f.StorageKey == storageKey && f.ContentType == "image/png"));
        });

        var c2 = await LoginAsync(factory, u2.Email);
        var getChatFile = await c2.GetAsync($"/Chat/File/{attachmentId}?inline=true");
        Assert.Equal(HttpStatusCode.OK, getChatFile.StatusCode);
        Assert.Equal(TinyPng, await getChatFile.Content.ReadAsByteArrayAsync());

        // Public /uploads/ endpoint must reject private chat keys
        var anon = factory.CreateNoRedirectClient();
        var bypassResp = await anon.GetAsync($"/uploads/{storageKey}");
        Assert.Equal(HttpStatusCode.NotFound, bypassResp.StatusCode);
    }
}
