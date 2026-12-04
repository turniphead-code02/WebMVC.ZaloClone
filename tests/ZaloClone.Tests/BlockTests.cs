using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using ZaloClone.Tests.Infrastructure;
using static ZaloClone.Tests.Infrastructure.TestData;
using static ZaloClone.Tests.Infrastructure.TestHelpers;

namespace ZaloClone.Tests;

[Collection(AppCollection.Name)]
public class BlockTests(ZaloAppFactory factory)
{
    private static async Task<bool> SuccessAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("success").GetBoolean();

    /// <summary>A, B là bạn, có hội thoại 1-1; trả về id hội thoại.</summary>
    private async Task<Guid> FriendsWithChatAsync(TestUser a, TestUser b, HttpClient clientA)
    {
        await MakeFriendsAsync(factory, a.Id, b.Id);
        await PostFormWithTokenAsync(clientA, "/Friend/StartChat", Form(("friendId", b.Id.ToString())));
        var (u1, u2) = ZaloClone.Infrastructure.UserPair.Order(a.Id, b.Id);
        Guid convId = Guid.Empty;
        await factory.WithDbAsync(async db =>
            convId = (await db.DirectConversations.SingleAsync(d => d.UserId1 == u1 && d.UserId2 == u2)).ConversationId);
        return convId;
    }

    [Fact(DisplayName = "BLK-01 Chặn thì hủy quan hệ bạn bè")]
    public async Task Block_RemovesFriendship()
    {
        var a = await CreateUserAsync(factory);
        var b = await CreateUserAsync(factory);
        await MakeFriendsAsync(factory, a.Id, b.Id);
        var clientA = await LoginAsync(factory, a.Email);

        var ok = await SuccessAsync(await PostFormWithTokenAsync(clientA, "/Friend/Block", Form(("friendId", b.Id.ToString()))));

        Assert.True(ok);
        await factory.WithDbAsync(async db =>
        {
            Assert.True(await db.UserBlocks.AnyAsync(x => x.BlockerId == a.Id && x.BlockedId == b.Id));
            Assert.False(await db.Friendships.AnyAsync(f =>
                (f.UserId1 == a.Id && f.UserId2 == b.Id) || (f.UserId1 == b.Id && f.UserId2 == a.Id)));
        });
    }

    [Fact(DisplayName = "BLK-02 Người bị chặn không tìm thấy người đã chặn mình")]
    public async Task Blocked_CannotFindBlocker()
    {
        var a = await CreateUserAsync(factory);
        var b = await CreateUserAsync(factory);
        var clientA = await LoginAsync(factory, a.Email);
        var clientB = await LoginAsync(factory, b.Email);

        await PostFormWithTokenAsync(clientA, "/Friend/Block", Form(("friendId", b.Id.ToString())));
        var json = await clientB.GetFromJsonAsync<JsonElement>($"/Friend/FindUser?keyword={Uri.EscapeDataString(a.Email)}");

        Assert.False(json.GetProperty("success").GetBoolean());
    }

    [Fact(DisplayName = "BLK-03 Bị chặn thì không gửi lời mời kết bạn được")]
    public async Task Blocked_CannotSendFriendRequest()
    {
        var a = await CreateUserAsync(factory);
        var b = await CreateUserAsync(factory);
        var clientA = await LoginAsync(factory, a.Email);
        var clientB = await LoginAsync(factory, b.Email);

        await PostFormWithTokenAsync(clientA, "/Friend/Block", Form(("friendId", b.Id.ToString())));
        var ok = await SuccessAsync(await PostFormWithTokenAsync(clientB, "/Friend/SendRequest", Form(("receiverId", a.Id.ToString()))));

        Assert.False(ok);
    }

    [Fact(DisplayName = "BLK-04 Đã có hội thoại 1-1, bị chặn thì cả hai không gửi tin được")]
    public async Task Blocked_CannotSendInExistingChat()
    {
        var a = await CreateUserAsync(factory);
        var b = await CreateUserAsync(factory);
        var clientA = await LoginAsync(factory, a.Email);
        var clientB = await LoginAsync(factory, b.Email);
        var convId = await FriendsWithChatAsync(a, b, clientA);

        var beforeBlock = await PostJsonWithTokenAsync(clientB, "/Chat/SendMessage", new { conversationId = convId, content = "trước khi chặn" });
        await PostFormWithTokenAsync(clientA, "/Friend/Block", Form(("friendId", b.Id.ToString())));
        var fromBlocked = await PostJsonWithTokenAsync(clientB, "/Chat/SendMessage", new { conversationId = convId, content = "sau khi bị chặn" });
        var fromBlocker = await PostJsonWithTokenAsync(clientA, "/Chat/SendMessage", new { conversationId = convId, content = "người chặn gửi" });

        Assert.True(beforeBlock.IsSuccessStatusCode);
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, fromBlocked.StatusCode);
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, fromBlocker.StatusCode);
    }

    [Fact(DisplayName = "BLK-05 Bị chặn thì nút Nhắn tin không mở được chat 1-1")]
    public async Task Blocked_CannotStartChat()
    {
        var a = await CreateUserAsync(factory);
        var b = await CreateUserAsync(factory);
        var clientA = await LoginAsync(factory, a.Email);
        var clientB = await LoginAsync(factory, b.Email);
        await MakeFriendsAsync(factory, a.Id, b.Id);

        await PostFormWithTokenAsync(clientA, "/Friend/Block", Form(("friendId", b.Id.ToString())));
        var ok = await SuccessAsync(await PostFormWithTokenAsync(clientB, "/Friend/StartChat", Form(("friendId", a.Id.ToString()))));

        Assert.False(ok);
    }

    [Fact(DisplayName = "BLK-06 Bỏ chặn giúp xóa trạng thái chặn và cho phép gửi lại lời mời kết bạn")]
    public async Task Unblock_RemovesBlockAndRestoresAbility()
    {
        var a = await CreateUserAsync(factory);
        var b = await CreateUserAsync(factory);
        var clientA = await LoginAsync(factory, a.Email);
        var clientB = await LoginAsync(factory, b.Email);
        await MakeFriendsAsync(factory, a.Id, b.Id);

        await PostFormWithTokenAsync(clientA, "/Friend/Block", Form(("friendId", b.Id.ToString())));
        var unblockOk = await SuccessAsync(await PostFormWithTokenAsync(clientA, "/Friend/Unblock", Form(("targetUserId", b.Id.ToString()))));
        var foundByA = await clientA.GetFromJsonAsync<JsonElement>(
            $"/Friend/FindUser?keyword={Uri.EscapeDataString(b.Email)}");
        var foundByB = await clientB.GetFromJsonAsync<JsonElement>(
            $"/Friend/FindUser?keyword={Uri.EscapeDataString(a.Email)}");
        var reqAfterUnblock = await SuccessAsync(await PostFormWithTokenAsync(clientB, "/Friend/SendRequest", Form(("receiverId", a.Id.ToString()))));

        Assert.True(unblockOk);
        Assert.True(foundByA.GetProperty("success").GetBoolean());
        Assert.True(foundByB.GetProperty("success").GetBoolean());
        Assert.True(reqAfterUnblock);
        await factory.WithDbAsync(async db =>
            Assert.False(await db.UserBlocks.AnyAsync(x => x.BlockerId == a.Id && x.BlockedId == b.Id)));
    }

    [Fact(DisplayName = "FRD-09 Hủy kết bạn xóa quan hệ bạn bè trong DB")]
    public async Task Unfriend_RemovesFriendship()
    {
        var a = await CreateUserAsync(factory);
        var b = await CreateUserAsync(factory);
        var clientA = await LoginAsync(factory, a.Email);
        await MakeFriendsAsync(factory, a.Id, b.Id);

        var unfriendOk = await SuccessAsync(await PostFormWithTokenAsync(clientA, "/Friend/Unfriend", Form(("friendId", b.Id.ToString()))));

        Assert.True(unfriendOk);
        var (u1, u2) = ZaloClone.Infrastructure.UserPair.Order(a.Id, b.Id);
        await factory.WithDbAsync(async db =>
            Assert.False(await db.Friendships.AnyAsync(f => f.UserId1 == u1 && f.UserId2 == u2)));
    }
}
