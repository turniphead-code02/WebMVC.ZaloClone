using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using ZaloClone.Tests.Infrastructure;
using static ZaloClone.Tests.Infrastructure.TestData;
using static ZaloClone.Tests.Infrastructure.TestHelpers;

namespace ZaloClone.Tests;

[Collection(AppCollection.Name)]
public class FriendTests(ZaloAppFactory factory)
{
    private static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage response) =>
        await response.Content.ReadFromJsonAsync<JsonElement>();

    [Fact(DisplayName = "FRD-01 Tìm người dùng theo email")]
    public async Task FindUser_ByEmail_ReturnsUser()
    {
        var a = await CreateUserAsync(factory, "Người Tìm");
        var b = await CreateUserAsync(factory, "Người Được Tìm");
        var client = await LoginAsync(factory, a.Email);

        var json = await client.GetFromJsonAsync<JsonElement>($"/Friend/FindUser?keyword={Uri.EscapeDataString(b.Email)}");

        Assert.True(json.GetProperty("success").GetBoolean());
        Assert.Contains(b.Id.ToString(), json.GetRawText());
    }

    [Fact(DisplayName = "FRD-03 Không tự gửi lời mời kết bạn cho chính mình")]
    public async Task SendRequest_ToSelf_IsRejected()
    {
        var a = await CreateUserAsync(factory);
        var client = await LoginAsync(factory, a.Email);

        var json = await ReadJsonAsync(await PostFormWithTokenAsync(client, "/Friend/SendRequest", Form(("receiverId", a.Id.ToString()))));

        Assert.False(json.GetProperty("success").GetBoolean());
    }

    [Fact(DisplayName = "FRD-04 Gửi trùng lời mời kết bạn thì bị từ chối")]
    public async Task SendRequest_Twice_IsRejected()
    {
        var a = await CreateUserAsync(factory);
        var b = await CreateUserAsync(factory);
        var client = await LoginAsync(factory, a.Email);

        var first = await ReadJsonAsync(await PostFormWithTokenAsync(client, "/Friend/SendRequest", Form(("receiverId", b.Id.ToString()))));
        var second = await ReadJsonAsync(await PostFormWithTokenAsync(client, "/Friend/SendRequest", Form(("receiverId", b.Id.ToString()))));

        Assert.True(first.GetProperty("success").GetBoolean());
        Assert.False(second.GetProperty("success").GetBoolean());
    }

    [Fact(DisplayName = "FRD-05 Gửi rồi chấp nhận lời mời thì thành bạn bè, badge về 0")]
    public async Task SendAndAccept_CreatesFriendship()
    {
        var a = await CreateUserAsync(factory);
        var b = await CreateUserAsync(factory);
        var clientA = await LoginAsync(factory, a.Email);
        var clientB = await LoginAsync(factory, b.Email);

        await PostFormWithTokenAsync(clientA, "/Friend/SendRequest", Form(("receiverId", b.Id.ToString())));
        var pendingBefore = await clientB.GetFromJsonAsync<JsonElement>("/Friend/PendingCount");

        Guid requestId = Guid.Empty;
        await factory.WithDbAsync(async db =>
            requestId = (await db.FriendRequests.SingleAsync(r => r.SenderId == a.Id && r.ReceiverId == b.Id)).Id);
        var accept = await ReadJsonAsync(await PostFormWithTokenAsync(clientB, "/Friend/AcceptRequest", Form(("requestId", requestId.ToString()))));
        var pendingAfter = await clientB.GetFromJsonAsync<JsonElement>("/Friend/PendingCount");

        Assert.Equal(1, pendingBefore.GetProperty("data").GetInt32());
        Assert.True(accept.GetProperty("success").GetBoolean());
        Assert.Equal(0, pendingAfter.GetProperty("data").GetInt32());
        await factory.WithDbAsync(async db =>
            Assert.True(await db.Friendships.AnyAsync(f =>
                (f.UserId1 == a.Id && f.UserId2 == b.Id) || (f.UserId1 == b.Id && f.UserId2 == a.Id))));
    }

    [Fact(DisplayName = "FRD-06 Người khác không chấp nhận hộ lời mời không gửi cho mình")]
    public async Task AcceptRequest_ByOtherUser_IsRejected()
    {
        var a = await CreateUserAsync(factory);
        var b = await CreateUserAsync(factory);
        var c = await CreateUserAsync(factory);
        var clientA = await LoginAsync(factory, a.Email);
        var clientC = await LoginAsync(factory, c.Email);

        await PostFormWithTokenAsync(clientA, "/Friend/SendRequest", Form(("receiverId", b.Id.ToString())));
        Guid requestId = Guid.Empty;
        await factory.WithDbAsync(async db =>
            requestId = (await db.FriendRequests.SingleAsync(r => r.SenderId == a.Id && r.ReceiverId == b.Id)).Id);

        var json = await ReadJsonAsync(await PostFormWithTokenAsync(clientC, "/Friend/AcceptRequest", Form(("requestId", requestId.ToString()))));

        Assert.False(json.GetProperty("success").GetBoolean());
    }

    [Fact(DisplayName = "FRD-08 Nút Nhắn tin: chưa là bạn thì bị từ chối, là bạn thì mở được chat 1-1")]
    public async Task StartChat_RequiresFriendship()
    {
        var a = await CreateUserAsync(factory);
        var b = await CreateUserAsync(factory);
        var client = await LoginAsync(factory, a.Email);

        var notFriend = await ReadJsonAsync(await PostFormWithTokenAsync(client, "/Friend/StartChat", Form(("friendId", b.Id.ToString()))));
        await MakeFriendsAsync(factory, a.Id, b.Id);
        var friend = await ReadJsonAsync(await PostFormWithTokenAsync(client, "/Friend/StartChat", Form(("friendId", b.Id.ToString()))));
        var again = await ReadJsonAsync(await PostFormWithTokenAsync(client, "/Friend/StartChat", Form(("friendId", b.Id.ToString()))));

        Assert.False(notFriend.GetProperty("success").GetBoolean());
        Assert.True(friend.GetProperty("success").GetBoolean());
        Assert.True(again.GetProperty("success").GetBoolean());
        // Bấm lần 2 phải mở lại đúng hội thoại cũ, không tạo hội thoại mới
        var (u1, u2) = ZaloClone.Infrastructure.UserPair.Order(a.Id, b.Id);
        await factory.WithDbAsync(async db =>
            Assert.Equal(1, await db.DirectConversations.CountAsync(d => d.UserId1 == u1 && d.UserId2 == u2)));
    }
}
