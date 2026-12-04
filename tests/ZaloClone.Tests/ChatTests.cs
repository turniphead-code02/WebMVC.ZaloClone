using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ZaloClone.Models.Entities;
using ZaloClone.Tests.Infrastructure;
using static ZaloClone.Tests.Infrastructure.TestHelpers;

namespace ZaloClone.Tests;

[Collection(AppCollection.Name)]
public class ChatTests(ZaloAppFactory factory)
{
    /// <summary>Tạo hội thoại 1-1 riêng cho từng test để không ảnh hưởng dữ liệu mẫu.</summary>
    private async Task<Guid> CreateConversationAsync(Guid a, Guid b, int messageCount = 1, Guid? sender = null)
    {
        var conversationId = Guid.NewGuid();
        await factory.WithDbAsync(async db =>
        {
            var now = DateTimeOffset.UtcNow;
            db.Conversations.Add(new Conversation { Id = conversationId, IsGroup = false, Title = "Test", CreatedById = a });
            db.ConversationMembers.Add(new ConversationMember { ConversationId = conversationId, UserId = a });
            db.ConversationMembers.Add(new ConversationMember { ConversationId = conversationId, UserId = b });
            for (var i = 1; i <= messageCount; i++)
            {
                db.Messages.Add(new Message
                {
                    Id = Guid.NewGuid(),
                    ConversationId = conversationId,
                    SenderId = sender ?? a,
                    Content = $"Tin {i}",
                    CreatedAt = now.AddMinutes(-messageCount + i)
                });
            }
            await db.SaveChangesAsync();
        });
        return conversationId;
    }

    private static async Task<List<string>> GetMessageContentsAsync(HttpClient client, Guid conversationId)
    {
        var json = await client.GetFromJsonAsync<JsonElement>($"/Home/GetConversationData?conversationId={conversationId}");
        return json.GetProperty("messages").EnumerateArray()
            .Select(m => m.GetProperty("content").GetString() ?? string.Empty)
            .ToList();
    }

    [Fact(DisplayName = "CHAT-13 Không thu hồi được tin nhắn của người khác")]
    public async Task RecallMessage_OfAnotherUser_IsRejected()
    {
        var conversationId = await CreateConversationAsync(User1Id, User2Id, sender: User2Id);
        Guid messageId = Guid.Empty;
        await factory.WithDbAsync(db =>
        {
            messageId = db.Messages.Single(m => m.ConversationId == conversationId).Id;
            return Task.CompletedTask;
        });
        var client = await LoginAsync(factory, "user1@zalo.local");

        var response = await PostJsonWithTokenAsync(client, "/Chat/RecallMessage", new { messageId });
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("\"success\":false", body); // bị chặn bởi logic nghiệp vụ, không phải do thiếu token
    }

    [Fact(DisplayName = "CHAT-16 Không gửi được tin vào hội thoại mình không tham gia")]
    public async Task SendMessage_ToForeignConversation_IsRejected()
    {
        var conversationId = await CreateConversationAsync(User1Id, User2Id);
        var outsider = await LoginAsync(factory, "user3@zalo.local");

        var response = await PostJsonWithTokenAsync(outsider, "/Chat/SendMessage", new { conversationId, content = "xâm nhập" });
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("\"success\":false", body);
    }

    [Theory(DisplayName = "CHAT-CSRF POST chat thiếu antiforgery token thì bị từ chối")]
    [InlineData("/Chat/SendMessage")]
    [InlineData("/Chat/RecallMessage")]
    [InlineData("/Chat/TogglePinMessage")]
    public async Task ChatPost_WithoutToken_IsRejected(string url)
    {
        var conversationId = await CreateConversationAsync(User1Id, User2Id);
        Guid messageId = Guid.Empty;
        await factory.WithDbAsync(db =>
        {
            messageId = db.Messages.Single(m => m.ConversationId == conversationId).Id;
            return Task.CompletedTask;
        });
        var client = await LoginAsync(factory, "user1@zalo.local");

        var response = await client.PostAsJsonAsync(url, new { conversationId, content = "csrf", messageId });
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.DoesNotContain("\"success\"", body);
    }

    [Fact(DisplayName = "CHAT-15 Không đọc được tin nhắn của hội thoại mình không tham gia")]
    public async Task GetConversationData_ForeignConversation_IsDenied()
    {
        var conversationId = await CreateConversationAsync(User1Id, User2Id);
        var outsider = await LoginAsync(factory, "user3@zalo.local");

        var response = await outsider.GetAsync($"/Home/GetConversationData?conversationId={conversationId}");
        var body = await response.Content.ReadAsStringAsync();

        Assert.DoesNotContain("Tin 1", body);
    }

    [Fact(DisplayName = "CHAT-12 Tin đã thu hồi không lộ nội dung gốc khi tải lại hội thoại")]
    public async Task GetConversationData_RecalledMessage_HidesOriginalContent()
    {
        var conversationId = await CreateConversationAsync(User1Id, User2Id);
        await factory.WithDbAsync(async db =>
        {
            var message = db.Messages.Single(m => m.ConversationId == conversationId);
            message.IsRecalled = true;
            message.RecalledAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync();
        });
        var client = await LoginAsync(factory, "user1@zalo.local");

        var contents = await GetMessageContentsAsync(client, conversationId);

        Assert.DoesNotContain("Tin 1", contents);
    }

    [Fact(DisplayName = "CHAT-05 Hội thoại hơn 50 tin thì tải các tin mới nhất")]
    public async Task GetConversationData_MoreThan50Messages_ReturnsLatest()
    {
        var conversationId = await CreateConversationAsync(User1Id, User2Id, messageCount: 55);
        var client = await LoginAsync(factory, "user1@zalo.local");

        var contents = await GetMessageContentsAsync(client, conversationId);

        Assert.Contains("Tin 55", contents);
    }

    [Fact(DisplayName = "CHAT-25 API /Chat/Messages trả đủ isPinned và thông tin trả lời")]
    public async Task Messages_ReturnsPinAndReplyFields()
    {
        var conversationId = await CreateConversationAsync(User1Id, User2Id, messageCount: 2);
        await factory.WithDbAsync(async db =>
        {
            var list = db.Messages.Where(m => m.ConversationId == conversationId).OrderBy(m => m.CreatedAt).ToList();
            list[0].IsPinned = true;
            list[0].PinnedAt = DateTimeOffset.UtcNow;
            list[0].PinnedById = User1Id;
            list[1].ReplyToId = list[0].Id;
            await db.SaveChangesAsync();
        });
        var client = await LoginAsync(factory, "user1@zalo.local");

        var json = await client.GetFromJsonAsync<JsonElement>($"/Chat/Messages?conversationId={conversationId}");
        var messages = json.GetProperty("data").GetProperty("messages").EnumerateArray().ToList();

        Assert.True(messages[0].GetProperty("isPinned").GetBoolean());
        Assert.Equal("Tin 1", messages[1].GetProperty("replyToContent").GetString());
    }

    [Fact(DisplayName = "CHAT-27 Tin ghim cũ hơn trang đầu vẫn được trả trong pinnedMessage")]
    public async Task Messages_PinnedOutsideFirstPage_IsReturned()
    {
        var conversationId = await CreateConversationAsync(User1Id, User2Id, messageCount: 40);
        await factory.WithDbAsync(async db =>
        {
            var oldest = db.Messages.Where(m => m.ConversationId == conversationId).OrderBy(m => m.CreatedAt).First();
            oldest.IsPinned = true;
            oldest.PinnedAt = DateTimeOffset.UtcNow;
            oldest.PinnedById = User1Id;
            await db.SaveChangesAsync();
        });
        var client = await LoginAsync(factory, "user1@zalo.local");

        var json = await client.GetFromJsonAsync<JsonElement>($"/Chat/Messages?conversationId={conversationId}&take=30");
        var data = json.GetProperty("data");

        Assert.DoesNotContain(data.GetProperty("messages").EnumerateArray(), m => m.GetProperty("content").GetString() == "Tin 1");
        Assert.Equal("Tin 1", data.GetProperty("pinnedMessage").GetProperty("content").GetString());
    }

    [Fact(DisplayName = "CHAT-26 Tải tin cũ hơn theo mốc trả đúng trang và hasMore")]
    public async Task Messages_Before_ReturnsOlderPage()
    {
        var conversationId = await CreateConversationAsync(User1Id, User2Id, messageCount: 45);
        var client = await LoginAsync(factory, "user1@zalo.local");

        var first = await client.GetFromJsonAsync<JsonElement>($"/Chat/Messages?conversationId={conversationId}&take=30");
        var firstPage = first.GetProperty("data");
        var oldestId = firstPage.GetProperty("messages")[0].GetProperty("id").GetGuid();
        var second = await client.GetFromJsonAsync<JsonElement>($"/Chat/Messages?conversationId={conversationId}&before={oldestId}&take=30");
        var secondPage = second.GetProperty("data");
        var secondContents = secondPage.GetProperty("messages").EnumerateArray().Select(m => m.GetProperty("content").GetString()).ToList();

        Assert.True(firstPage.GetProperty("hasMore").GetBoolean());
        Assert.Equal("Tin 16", firstPage.GetProperty("messages")[0].GetProperty("content").GetString());
        Assert.Equal(15, secondContents.Count);
        Assert.Equal("Tin 1", secondContents[0]);
        Assert.Equal("Tin 15", secondContents[^1]);
        Assert.False(secondPage.GetProperty("hasMore").GetBoolean());
    }

    [Fact(DisplayName = "CHAT-30 Thả cảm xúc bật/tắt đúng và từ chối emoji lạ, tin thu hồi hoặc người ngoài")]
    public async Task ToggleReaction_AddsTogglesAndRejectsInvalidOrNonMember()
    {
        var conversationId = await CreateConversationAsync(User1Id, User2Id, messageCount: 2);
        Guid msgId = Guid.Empty;
        Guid recalledId = Guid.Empty;
        await factory.WithDbAsync(async db =>
        {
            var list = db.Messages.Where(m => m.ConversationId == conversationId).OrderBy(m => m.CreatedAt).ToList();
            msgId = list[0].Id;
            list[1].IsRecalled = true;
            list[1].RecalledAt = DateTimeOffset.UtcNow;
            recalledId = list[1].Id;
            await db.SaveChangesAsync();
        });

        var client1 = await LoginAsync(factory, "user1@zalo.local");
        var outsider = await LoginAsync(factory, "user3@zalo.local");

        var addResp = await PostJsonWithTokenAsync(client1, "/Chat/ToggleReaction", new { messageId = msgId, emoji = "👍" });
        var addJson = JsonDocument.Parse(await addResp.Content.ReadAsStringAsync()).RootElement;
        Assert.True(addResp.IsSuccessStatusCode);
        Assert.Single(addJson.GetProperty("data").EnumerateArray());
        Assert.Equal(1, addJson.GetProperty("data")[0].GetProperty("count").GetInt32());

        var removeResp = await PostJsonWithTokenAsync(client1, "/Chat/ToggleReaction", new { messageId = msgId, emoji = "👍" });
        var removeJson = JsonDocument.Parse(await removeResp.Content.ReadAsStringAsync()).RootElement;
        Assert.Empty(removeJson.GetProperty("data").EnumerateArray());

        var invalidEmoji = await PostJsonWithTokenAsync(client1, "/Chat/ToggleReaction", new { messageId = msgId, emoji = "🤖" });
        var onRecalled = await PostJsonWithTokenAsync(client1, "/Chat/ToggleReaction", new { messageId = recalledId, emoji = "👍" });
        var byOutsider = await PostJsonWithTokenAsync(outsider, "/Chat/ToggleReaction", new { messageId = msgId, emoji = "👍" });

        Assert.Equal(HttpStatusCode.BadRequest, invalidEmoji.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, onRecalled.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, byOutsider.StatusCode);
    }

    [Fact(DisplayName = "CHAT-31 Tìm kiếm tin nhắn trong hội thoại hỗ trợ tiếng Việt không dấu và chặn người ngoài")]
    public async Task SearchMessages_SupportsVietnameseWithoutDiacriticsAndBlocksOutsider()
    {
        var conversationId = await CreateConversationAsync(User1Id, User2Id, messageCount: 0);
        await factory.WithDbAsync(async db =>
        {
            var now = DateTimeOffset.UtcNow;
            db.Messages.AddRange(
                new Message { Id = Guid.NewGuid(), ConversationId = conversationId, SenderId = User1Id, Content = "Nhớ nộp báo cáo đồ án trước 20h nhé", CreatedAt = now.AddMinutes(-2) },
                new Message { Id = Guid.NewGuid(), ConversationId = conversationId, SenderId = User2Id, Content = "Tin đã thu hồi báo cáo", IsRecalled = true, RecalledAt = now, CreatedAt = now.AddMinutes(-1) });
            await db.SaveChangesAsync();
        });

        var client1 = await LoginAsync(factory, "user1@zalo.local");
        var outsider = await LoginAsync(factory, "user3@zalo.local");

        var searchJson = await client1.GetFromJsonAsync<JsonElement>($"/Chat/SearchMessages?conversationId={conversationId}&q=bao%20cao");
        var hits = searchJson.GetProperty("data").EnumerateArray().ToList();

        Assert.Single(hits);
        Assert.Contains("nộp báo cáo", hits[0].GetProperty("content").GetString());

        var outsiderResp = await outsider.GetAsync($"/Chat/SearchMessages?conversationId={conversationId}&q=bao%20cao");
        Assert.Equal(HttpStatusCode.BadRequest, outsiderResp.StatusCode);
    }

    [Fact(DisplayName = "CHAT-32 Xem ảnh inline Lightbox trả inline và chặn người ngoài hội thoại")]
    public async Task DownloadFile_InlineImagePreview_ReturnsInlineAndBlocksOutsider()
    {
        var conversationId = await CreateConversationAsync(User1Id, User2Id, messageCount: 0);
        var client1 = await LoginAsync(factory, "user1@zalo.local");
        var outsider = await LoginAsync(factory, "user3@zalo.local");

        var token = await GetAntiForgeryTokenAsync(client1, $"/?conversationId={conversationId}");
        var pngBytes = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+a8b8AAAAASUVORK5CYII=");
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent(conversationId.ToString()), "conversationId");
        var fileContent = new ByteArrayContent(pngBytes);
        fileContent.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/png");
        form.Add(fileContent, "file", "anh-test.png");

        using var uploadReq = new HttpRequestMessage(HttpMethod.Post, "/Chat/UploadFile") { Content = form };
        uploadReq.Headers.Add("RequestVerificationToken", token);
        var uploadResp = await client1.SendAsync(uploadReq);
        Assert.True(uploadResp.IsSuccessStatusCode);

        var attJson = await client1.GetFromJsonAsync<JsonElement>($"/Chat/Attachments?conversationId={conversationId}");
        var attachmentId = attJson.GetProperty("data")[0].GetProperty("id").GetGuid();

        var inlineResp = await client1.GetAsync($"/Chat/File/{attachmentId}?inline=true");
        var outsiderResp = await outsider.GetAsync($"/Chat/File/{attachmentId}?inline=true");

        Assert.Equal(HttpStatusCode.OK, inlineResp.StatusCode);
        Assert.NotEqual("attachment", inlineResp.Content.Headers.ContentDisposition?.DispositionType);
        Assert.Equal(HttpStatusCode.Redirect, outsiderResp.StatusCode);
        Assert.Contains("/Account/AccessDenied", outsiderResp.Headers.Location?.OriginalString);
    }
}
