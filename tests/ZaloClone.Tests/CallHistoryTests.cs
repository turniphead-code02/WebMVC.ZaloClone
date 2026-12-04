using System.Security.Claims;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using ZaloClone.Data;
using ZaloClone.Hubs;
using ZaloClone.Infrastructure;
using ZaloClone.Models.Entities;
using ZaloClone.Tests.Infrastructure;
using static ZaloClone.Tests.Infrastructure.TestHelpers;

namespace ZaloClone.Tests;

[Collection(AppCollection.Name)]
public class CallHistoryTests(ZaloAppFactory factory)
{
    private async Task<Guid> CreateDirectConvAsync(TestData.TestUser a, TestData.TestUser b)
    {
        await TestData.MakeFriendsAsync(factory, a.Id, b.Id);
        var (u1, u2) = UserPair.Order(a.Id, b.Id);
        Guid convId = Guid.Empty;
        await factory.WithDbAsync(async db =>
        {
            var conv = new Conversation { Id = Guid.NewGuid(), IsGroup = false };
            db.Conversations.Add(conv);
            await db.SaveChangesAsync();

            db.DirectConversations.Add(new DirectConversation { ConversationId = conv.Id, UserId1 = u1, UserId2 = u2 });
            db.ConversationMembers.AddRange(
                new ConversationMember { ConversationId = conv.Id, UserId = a.Id, Role = "Member" },
                new ConversationMember { ConversationId = conv.Id, UserId = b.Id, Role = "Member" });
            await db.SaveChangesAsync();
            convId = conv.Id;
        });
        return convId;
    }

    private ChatHub CreateHub(AppDbContext db, TestData.TestUser user, RecordingClientProxy proxy, out IServiceScope scope)
    {
        scope = factory.Services.CreateScope();
        var hub = new ChatHub(db, scope.ServiceProvider, NullLogger<ChatHub>.Instance)
        {
            Context = new StubHubCallerContext(user),
            Clients = new StubHubCallerClients(proxy)
        };
        return hub;
    }

    [Fact(DisplayName = "CALL-01 Gọi được -> Nghe máy -> Kết thúc lưu 1 tin nhắn System kèm thời lượng và cập nhật LastMessage")]
    public async Task AcceptedAndEndedCall_PersistsCallDurationSystemMessageOnce()
    {
        var caller = await TestData.CreateUserAsync(factory, "Người Gọi 01");
        var callee = await TestData.CreateUserAsync(factory, "Người Nghe 01");
        var convId = await CreateDirectConvAsync(caller, callee);

        var proxy = new RecordingClientProxy();
        using var callerScope = factory.Services.CreateScope();
        var callerDb = callerScope.ServiceProvider.GetRequiredService<AppDbContext>();
        using var callerHub = CreateHub(callerDb, caller, proxy, out var s1);
        using var calleeScope = factory.Services.CreateScope();
        var calleeDb = calleeScope.ServiceProvider.GetRequiredService<AppDbContext>();
        using var calleeHub = CreateHub(calleeDb, callee, proxy, out var s2);
        using var _1 = s1;
        using var _2 = s2;

        await callerHub.CallUser(convId);
        await calleeHub.AcceptCall(convId, caller.Id);
        await callerHub.EndCall(convId);
        await calleeHub.EndCall(convId); // Gọi lại lần 2 không được ghi trùng lịch sử

        await factory.WithDbAsync(async db =>
        {
            var sysMessages = await db.Messages.AsNoTracking()
                .Where(m => m.ConversationId == convId && m.MessageType == "System")
                .ToListAsync();

            Assert.Single(sysMessages);
            Assert.Null(sysMessages[0].SenderId);
            Assert.StartsWith("📞 Cuộc gọi thoại đã kết thúc • ", sysMessages[0].Content);

            var conv = await db.Conversations.AsNoTracking().SingleAsync(c => c.Id == convId);
            Assert.Equal(sysMessages[0].Id, conv.LastMessageId);
        });

        Assert.Single(proxy.Sent, call => call.Method == "ReceiveMessage");
    }

    [Fact(DisplayName = "CALL-02 Từ chối cuộc gọi lưu 1 tin nhắn System thông báo bị từ chối")]
    public async Task RejectedCall_PersistsRejectedSystemMessage()
    {
        var caller = await TestData.CreateUserAsync(factory, "Người Gọi 02");
        var callee = await TestData.CreateUserAsync(factory, "Người Từ Chối 02");
        var convId = await CreateDirectConvAsync(caller, callee);

        var proxy = new RecordingClientProxy();
        using var callerScope = factory.Services.CreateScope();
        var callerDb = callerScope.ServiceProvider.GetRequiredService<AppDbContext>();
        using var callerHub = CreateHub(callerDb, caller, proxy, out var s1);
        using var calleeScope = factory.Services.CreateScope();
        var calleeDb = calleeScope.ServiceProvider.GetRequiredService<AppDbContext>();
        using var calleeHub = CreateHub(calleeDb, callee, proxy, out var s2);
        using var _1 = s1;
        using var _2 = s2;

        await callerHub.CallUser(convId);
        await calleeHub.RejectCall(convId, caller.Id);

        await factory.WithDbAsync(async db =>
        {
            var sysMessages = await db.Messages.AsNoTracking()
                .Where(m => m.ConversationId == convId && m.MessageType == "System")
                .ToListAsync();

            Assert.Single(sysMessages);
            Assert.Null(sysMessages[0].SenderId);
            Assert.Equal("📞 Cuộc gọi thoại bị từ chối", sysMessages[0].Content);
        });
    }

    [Fact(DisplayName = "CALL-03 Cúp máy trước khi đối phương nghe lưu 1 tin nhắn System cuộc gọi nhỡ")]
    public async Task MissedCall_BeforeAccept_PersistsMissedCallSystemMessage()
    {
        var caller = await TestData.CreateUserAsync(factory, "Người Gọi Nhỡ");
        var callee = await TestData.CreateUserAsync(factory, "Người Không Nghe");
        var convId = await CreateDirectConvAsync(caller, callee);

        var proxy = new RecordingClientProxy();
        using var callerScope = factory.Services.CreateScope();
        var callerDb = callerScope.ServiceProvider.GetRequiredService<AppDbContext>();
        using var callerHub = CreateHub(callerDb, caller, proxy, out var s1);
        using var _1 = s1;

        await callerHub.CallUser(convId);
        await callerHub.EndCall(convId);

        await factory.WithDbAsync(async db =>
        {
            var sysMessages = await db.Messages.AsNoTracking()
                .Where(m => m.ConversationId == convId && m.MessageType == "System")
                .ToListAsync();

            Assert.Single(sysMessages);
            Assert.Null(sysMessages[0].SenderId);
            Assert.Equal($"📞 Cuộc gọi nhỡ từ {caller.DisplayName}", sysMessages[0].Content);
        });
    }

    private sealed class RecordingClientProxy : IClientProxy
    {
        public List<(string Method, object?[] Args)> Sent { get; } = [];

        public Task SendCoreAsync(string method, object?[] args, CancellationToken cancellationToken = default)
        {
            Sent.Add((method, args));
            return Task.CompletedTask;
        }
    }

    private sealed class StubHubCallerClients(IClientProxy proxy) : IHubCallerClients
    {
        public IClientProxy All => proxy;
        public IClientProxy AllExcept(IReadOnlyList<string> excludedConnectionIds) => proxy;
        public IClientProxy Caller => proxy;
        public IClientProxy Client(string connectionId) => proxy;
        public IClientProxy Clients(IReadOnlyList<string> connectionIds) => proxy;
        public IClientProxy Group(string groupName) => proxy;
        public IClientProxy GroupExcept(string groupName, IReadOnlyList<string> excludedConnectionIds) => proxy;
        public IClientProxy Groups(IReadOnlyList<string> groupNames) => proxy;
        public IClientProxy Others => proxy;
        public IClientProxy OthersInGroup(string groupName) => proxy;
        public IClientProxy User(string userId) => proxy;
        public IClientProxy Users(IReadOnlyList<string> userIds) => proxy;
    }

    private sealed class StubHubCallerContext(TestData.TestUser user) : HubCallerContext
    {
        private readonly ClaimsPrincipal _principal = new(new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new Claim(ClaimTypes.Name, user.DisplayName),
            new Claim(ClaimTypes.Email, user.Email)
        ], "TestAuth"));

        public override string ConnectionId { get; } = $"conn-{Guid.NewGuid():N}";
        public override string? UserIdentifier => user.Id.ToString();
        public override ClaimsPrincipal? User => _principal;
        public override IDictionary<object, object?> Items { get; } = new Dictionary<object, object?>();
        public override IFeatureCollection Features { get; } = new FeatureCollection();
        public override CancellationToken ConnectionAborted => CancellationToken.None;
        public override void Abort() { }
    }
}
