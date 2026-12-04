using System.Net;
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

    [Fact(DisplayName = "GRP-CSRF Có token thì request vào tới action")]
    public async Task GroupPost_WithToken_ReachesAction()
    {
        var client = await LoginAsync(factory, "user1@zalo.local");

        // groupId rỗng: action trả lỗi nghiệp vụ dạng JSON, chứng tỏ đã qua bước kiểm tra token
        var response = await PostJsonWithTokenAsync(client, "/Group/Leave", new { groupId = Guid.Empty });
        var body = await response.Content.ReadAsStringAsync();

        Assert.Contains("\"success\":false", body);
    }
}
