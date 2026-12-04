using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using ZaloClone.Tests.Infrastructure;
using static ZaloClone.Tests.Infrastructure.TestHelpers;

namespace ZaloClone.Tests;

[Collection(AppCollection.Name)]
public class GroupTests(ZaloAppFactory factory)
{
    [Theory(DisplayName = "GRP-CSRF POST nhóm thiếu antiforgery token thì bị từ chối")]
    [InlineData("/Group/AddMembers")]
    [InlineData("/Group/RemoveMember")]
    [InlineData("/Group/Leave")]
    public async Task GroupPost_WithoutToken_IsRejected(string url)
    {
        var client = await LoginAsync(factory, "user1@zalo.local");
        var groupId = Guid.Parse("10000000-0000-0000-0000-000000000001");

        var response = await client.PostAsync(url, System.Net.Http.Json.JsonContent.Create(new { groupId, memberId = User2Id, memberIds = new[] { User2Id } }));
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.DoesNotContain("\"success\"", body); // bị chặn bởi antiforgery, chưa vào tới action
    }

    [Fact(DisplayName = "GRP-CSRF Tạo nhóm bằng form từ trang khác (không token) bị từ chối")]
    public async Task CreateGroup_WithoutToken_IsRejected()
    {
        var client = await LoginAsync(factory, "user1@zalo.local");

        var response = await client.PostAsync("/Group/Create", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Title"] = "Nhóm giả mạo",
            ["MemberIds"] = User2Id.ToString()
        }));
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.DoesNotContain("\"success\"", body);
    }

    /// <summary>Owner tạo nhóm với các bạn bè cho trước; trả về (response JSON, groupId).</summary>
    private async Task<(JsonElement Json, Guid GroupId)> CreateGroupAsync(HttpClient ownerClient, params Guid[] memberIds)
    {
        var fields = new List<KeyValuePair<string, string>> { new("Title", "Nhóm test") };
        fields.AddRange(memberIds.Select(id => new KeyValuePair<string, string>("MemberIds", id.ToString())));
        var response = await TestData.PostFormWithTokenAsync(ownerClient, "/Group/Create", fields);
        var raw = await response.Content.ReadAsStringAsync();
        Assert.True(raw.TrimStart().StartsWith('{'), $"/Group/Create trả {(int)response.StatusCode} {response.Headers.Location}: {raw[..Math.Min(300, raw.Length)]}");
        var json = JsonDocument.Parse(raw).RootElement;
        var groupId = json.GetProperty("success").GetBoolean()
            ? json.GetProperty("data").GetProperty("id").GetGuid()
            : Guid.Empty;
        return (json, groupId);
    }

    /// <summary>Owner + 2 bạn (đủ 3 người) và 1 người bạn chưa vào nhóm.</summary>
    private async Task<(TestData.TestUser Owner, TestData.TestUser M1, TestData.TestUser M2, TestData.TestUser Outsider)> FourFriendsAsync()
    {
        var owner = await TestData.CreateUserAsync(factory, "Trưởng Nhóm");
        var m1 = await TestData.CreateUserAsync(factory, "Thành Viên 1");
        var m2 = await TestData.CreateUserAsync(factory, "Thành Viên 2");
        var outsider = await TestData.CreateUserAsync(factory, "Người Ngoài");
        foreach (var u in new[] { m1, m2, outsider })
        {
            await TestData.MakeFriendsAsync(factory, owner.Id, u.Id);
        }
        await TestData.MakeFriendsAsync(factory, m1.Id, outsider.Id);
        return (owner, m1, m2, outsider);
    }

    [Fact(DisplayName = "GRP-01 Tạo nhóm chỉ 2 người (mình + 1 bạn) thì bị từ chối")]
    public async Task CreateGroup_WithOneFriend_IsRejected()
    {
        var (owner, m1, _, _) = await FourFriendsAsync();
        var client = await LoginAsync(factory, owner.Email);

        var (json, _) = await CreateGroupAsync(client, m1.Id);

        Assert.False(json.GetProperty("success").GetBoolean());
    }

    [Fact(DisplayName = "GRP-02 Người chưa phải bạn bè không được tính vào số thành viên tối thiểu")]
    public async Task CreateGroup_WithNonFriend_IsRejected()
    {
        var (owner, m1, _, _) = await FourFriendsAsync();
        var stranger = await TestData.CreateUserAsync(factory, "Người Lạ");
        var client = await LoginAsync(factory, owner.Email);

        var (json, _) = await CreateGroupAsync(client, m1.Id, stranger.Id);

        Assert.False(json.GetProperty("success").GetBoolean());
    }

    [Fact(DisplayName = "GRP-03 Tạo nhóm đủ 3 người thì thành công, người tạo là trưởng nhóm")]
    public async Task CreateGroup_WithTwoFriends_Succeeds()
    {
        var (owner, m1, m2, _) = await FourFriendsAsync();
        var client = await LoginAsync(factory, owner.Email);

        var (json, groupId) = await CreateGroupAsync(client, m1.Id, m2.Id);

        Assert.True(json.GetProperty("success").GetBoolean());
        await factory.WithDbAsync(async db =>
        {
            var members = await db.ConversationMembers.Where(m => m.ConversationId == groupId && m.LeftAt == null).ToListAsync();
            Assert.Equal(3, members.Count);
            Assert.Equal("Admin", members.Single(m => m.UserId == owner.Id).Role);
        });
    }

    [Fact(DisplayName = "GRP-04 Thành viên thường không thêm được người vào nhóm")]
    public async Task AddMembers_ByNonOwner_IsRejected()
    {
        var (owner, m1, m2, outsider) = await FourFriendsAsync();
        var (_, groupId) = await CreateGroupAsync(await LoginAsync(factory, owner.Email), m1.Id, m2.Id);
        var memberClient = await LoginAsync(factory, m1.Email);

        var response = await PostJsonWithTokenAsync(memberClient, "/Group/AddMembers", new { groupId, memberIds = new[] { outsider.Id } });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        await factory.WithDbAsync(async db =>
            Assert.False(await db.ConversationMembers.AnyAsync(m => m.ConversationId == groupId && m.UserId == outsider.Id)));
    }

    [Fact(DisplayName = "GRP-05 Trưởng nhóm thêm được bạn bè vào nhóm")]
    public async Task AddMembers_ByOwner_Succeeds()
    {
        var (owner, m1, m2, outsider) = await FourFriendsAsync();
        var ownerClient = await LoginAsync(factory, owner.Email);
        var (_, groupId) = await CreateGroupAsync(ownerClient, m1.Id, m2.Id);

        var response = await PostJsonWithTokenAsync(ownerClient, "/Group/AddMembers", new { groupId, memberIds = new[] { outsider.Id } });

        Assert.True(response.IsSuccessStatusCode);
        await factory.WithDbAsync(async db =>
            Assert.True(await db.ConversationMembers.AnyAsync(m => m.ConversationId == groupId && m.UserId == outsider.Id && m.LeftAt == null)));
    }

    [Fact(DisplayName = "GRP-06 Thành viên thường không xóa được người khác, trưởng nhóm thì được")]
    public async Task RemoveMember_OnlyOwner()
    {
        var (owner, m1, m2, _) = await FourFriendsAsync();
        var ownerClient = await LoginAsync(factory, owner.Email);
        var (_, groupId) = await CreateGroupAsync(ownerClient, m1.Id, m2.Id);
        var memberClient = await LoginAsync(factory, m1.Email);

        var byMember = await PostJsonWithTokenAsync(memberClient, "/Group/RemoveMember", new { groupId, memberId = m2.Id });
        var byOwner = await PostJsonWithTokenAsync(ownerClient, "/Group/RemoveMember", new { groupId, memberId = m2.Id });

        Assert.Equal(HttpStatusCode.BadRequest, byMember.StatusCode);
        Assert.True(byOwner.IsSuccessStatusCode);
    }

    [Fact(DisplayName = "GRP-07 Trưởng nhóm rời nhóm thì quyền chuyển cho người khác")]
    public async Task Leave_ByOwner_TransfersOwnership()
    {
        var (owner, m1, m2, _) = await FourFriendsAsync();
        var ownerClient = await LoginAsync(factory, owner.Email);
        var (_, groupId) = await CreateGroupAsync(ownerClient, m1.Id, m2.Id);

        var response = await PostJsonWithTokenAsync(ownerClient, "/Group/Leave", new { groupId, newAdminUserId = m2.Id });

        Assert.True(response.IsSuccessStatusCode);
        await factory.WithDbAsync(async db =>
        {
            Assert.Equal("Admin", (await db.ConversationMembers.SingleAsync(m => m.ConversationId == groupId && m.UserId == m2.Id)).Role);
            Assert.NotNull((await db.ConversationMembers.SingleAsync(m => m.ConversationId == groupId && m.UserId == owner.Id)).LeftAt);
        });
    }

    [Fact(DisplayName = "GRP-08 Chỉ trưởng nhóm giải tán được; giải tán xong không ai gửi tin được")]
    public async Task Disband_OnlyOwner_AndBlocksSending()
    {
        var (owner, m1, m2, _) = await FourFriendsAsync();
        var ownerClient = await LoginAsync(factory, owner.Email);
        var (_, groupId) = await CreateGroupAsync(ownerClient, m1.Id, m2.Id);
        var memberClient = await LoginAsync(factory, m1.Email);

        var byMember = await PostJsonWithTokenAsync(memberClient, "/Group/Disband", new { groupId });
        var byOwner = await PostJsonWithTokenAsync(ownerClient, "/Group/Disband", new { groupId });
        var sendAfter = await PostJsonWithTokenAsync(memberClient, "/Chat/SendMessage", new { conversationId = groupId, content = "còn ai không" });

        Assert.Equal(HttpStatusCode.BadRequest, byMember.StatusCode);
        Assert.True(byOwner.IsSuccessStatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, sendAfter.StatusCode);
    }

    [Fact(DisplayName = "GRP-CSRF Có token thì request vào tới action")]
    public async Task GroupPost_WithToken_ReachesAction()
    {
        var client = await LoginAsync(factory, "user1@zalo.local");

        // groupId rỗng: action trả lỗi nghiệp vụ dạng JSON, chứng tỏ đã qua bước kiểm tra token
        var response = await PostJsonWithTokenAsync(client, "/Group/Leave", new { groupId = Guid.Empty });
        var body = await response.Content.ReadAsStringAsync();

        Assert.Contains("\"success\":false", body);
    }

    [Fact(DisplayName = "GRP-09 Trưởng nhóm không thể tự xóa chính mình bằng RemoveMember")]
    public async Task RemoveMember_OwnerCannotRemoveSelf()
    {
        var (owner, m1, m2, _) = await FourFriendsAsync();
        var ownerClient = await LoginAsync(factory, owner.Email);
        var (_, groupId) = await CreateGroupAsync(ownerClient, m1.Id, m2.Id);

        var response = await PostJsonWithTokenAsync(ownerClient, "/Group/RemoveMember", new { groupId, memberId = owner.Id });
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("\"success\":false", body);
        await factory.WithDbAsync(async db =>
        {
            var ownerMember = await db.ConversationMembers.SingleAsync(m => m.ConversationId == groupId && m.UserId == owner.Id);
            Assert.Null(ownerMember.LeftAt);
        });
    }

    [Fact(DisplayName = "GRP-10 Người ngoài nhóm bị từ chối khi gọi FriendsToInvite với groupId của nhóm")]
    public async Task FriendsToInvite_NonMember_Rejected()
    {
        var (owner, m1, m2, outsider) = await FourFriendsAsync();
        var ownerClient = await LoginAsync(factory, owner.Email);
        var (_, groupId) = await CreateGroupAsync(ownerClient, m1.Id, m2.Id);
        var outsiderClient = await LoginAsync(factory, outsider.Email);

        var response = await outsiderClient.GetAsync($"/Group/FriendsToInvite?groupId={groupId}");
        var body = await response.Content.ReadAsStringAsync();

        Assert.Contains("\"success\":false", body);
    }
}
