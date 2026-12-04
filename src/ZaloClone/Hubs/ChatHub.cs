using System.Collections.Concurrent;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using ZaloClone.Data;
using ZaloClone.Infrastructure;
using ZaloClone.Models.Entities;
using ZaloClone.Services.Chat;

namespace ZaloClone.Hubs;

[Authorize]
public class ChatHub : Hub
{
    private sealed class ActiveCallSession
    {
        public Guid ConversationId { get; init; }
        public Guid CallerId { get; init; }
        public string CallerName { get; init; } = string.Empty;
        public Guid? CalleeId { get; set; }
        public DateTimeOffset StartedAt { get; init; }
        public DateTimeOffset? AcceptedAt { get; set; }
    }

    private static readonly ConcurrentDictionary<Guid, ConcurrentDictionary<string, byte>> _onlineUsers = new();
    private static readonly ConcurrentDictionary<Guid, ActiveCallSession> _activeCalls = new();
    private static readonly object _presenceLock = new();

    private readonly AppDbContext _dbContext;
    private readonly IServiceProvider _serviceProvider;
    private readonly ILogger<ChatHub> _logger;

    public ChatHub(AppDbContext dbContext, IServiceProvider serviceProvider, ILogger<ChatHub> logger)
    {
        _dbContext = dbContext;
        _serviceProvider = serviceProvider;
        _logger = logger;
    }

    public static bool IsUserOnline(Guid userId)
    {
        lock (_presenceLock)
        {
            return _onlineUsers.TryGetValue(userId, out var connections) && !connections.IsEmpty;
        }
    }

    private async Task<bool> IsActiveUserAsync(Guid userId)
    {
        if (userId == Guid.Empty) return false;
        return await _dbContext.Users.AsNoTracking()
            .AnyAsync(u => u.Id == userId && !u.IsDeleted && !u.IsLocked && !u.MustChangePassword);
    }

    private async Task<List<Guid>> GetBlockedUserIdsAsync(Guid userId)
    {
        return await _dbContext.UserBlocks.AsNoTracking()
            .Where(b => b.BlockerId == userId || b.BlockedId == userId)
            .Select(b => b.BlockerId == userId ? b.BlockedId : b.BlockerId)
            .Distinct()
            .ToListAsync();
    }

    private async Task<List<Guid>> GetAuthorizedPeerIdsAsync(Guid conversationId, Guid userId, bool checkBlock = true)
    {
        if (!await IsActiveUserAsync(userId))
        {
            return new List<Guid>();
        }

        var isMember = await _dbContext.ConversationMembers.AsNoTracking()
            .AnyAsync(m => m.ConversationId == conversationId && m.UserId == userId && m.LeftAt == null);
        if (!isMember)
        {
            return new List<Guid>();
        }

        if (checkBlock)
        {
            var conv = await _dbContext.Conversations.AsNoTracking()
                .Include(c => c.DirectConversation)
                .FirstOrDefaultAsync(c => c.Id == conversationId);
            if (conv != null && !conv.IsGroup && conv.DirectConversation != null)
            {
                var u1 = conv.DirectConversation.UserId1;
                var u2 = conv.DirectConversation.UserId2;
                var isBlocked = await _dbContext.UserBlocks.AsNoTracking().AnyAsync(b =>
                    (b.BlockerId == u1 && b.BlockedId == u2) ||
                    (b.BlockerId == u2 && b.BlockedId == u1));
                if (isBlocked)
                {
                    return new List<Guid>();
                }
            }
        }

        return await _dbContext.ConversationMembers.AsNoTracking()
            .Where(m => m.ConversationId == conversationId && m.LeftAt == null && m.UserId != userId)
            .Select(m => m.UserId)
            .ToListAsync();
    }

    private async Task<List<string>> GetPeerUserGroupsAsync(Guid userId)
    {
        var convMemberIds = await _dbContext.ConversationMembers
            .Where(m => m.LeftAt == null && m.UserId != userId &&
                        _dbContext.ConversationMembers.Any(my => my.ConversationId == m.ConversationId && my.UserId == userId && my.LeftAt == null))
            .Select(m => m.UserId)
            .Distinct()
            .ToListAsync();

        var friendIds = await _dbContext.Friendships
            .Where(f => f.UserId1 == userId || f.UserId2 == userId)
            .Select(f => f.UserId1 == userId ? f.UserId2 : f.UserId1)
            .ToListAsync();

        var blockedIds = await GetBlockedUserIdsAsync(userId);

        return convMemberIds
            .Union(friendIds)
            .Except(blockedIds)
            .Distinct()
            .Select(GetUserGroupName)
            .ToList();
    }

    public override async Task OnConnectedAsync()
    {
        var userId = Context.User.GetUserId();
        if (userId != Guid.Empty)
        {
            if (!await IsActiveUserAsync(userId))
            {
                Context.Abort();
                return;
            }

            bool isFirstConnection;
            lock (_presenceLock)
            {
                var conns = _onlineUsers.GetOrAdd(userId, _ => new ConcurrentDictionary<string, byte>());
                isFirstConnection = conns.IsEmpty;
                conns.TryAdd(Context.ConnectionId, 0);
            }

            await Groups.AddToGroupAsync(Context.ConnectionId, GetUserGroupName(userId));

            if (isFirstConnection)
            {
                var peerGroups = await GetPeerUserGroupsAsync(userId);
                if (peerGroups.Count > 0)
                {
                    await Clients.Groups(peerGroups).SendAsync("PresenceChanged", new
                    {
                        userId,
                        isOnline = true,
                        lastActiveAt = DateTimeOffset.UtcNow
                    });
                }
            }

            _logger.LogInformation("User {UserId} connected with ConnectionId {ConnectionId}", userId, Context.ConnectionId);
        }

        await base.OnConnectedAsync();
    }

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        var userId = Context.User.GetUserId();
        if (userId != Guid.Empty)
        {
            bool wentOffline = false;
            lock (_presenceLock)
            {
                if (_onlineUsers.TryGetValue(userId, out var conns))
                {
                    conns.TryRemove(Context.ConnectionId, out _);
                    if (conns.IsEmpty)
                    {
                        _onlineUsers.TryRemove(userId, out _);
                        wentOffline = true;
                    }
                }
            }

            if (wentOffline)
            {
                var now = DateTimeOffset.UtcNow;
                var peerGroups = await GetPeerUserGroupsAsync(userId);
                if (peerGroups.Count > 0)
                {
                    await Clients.Groups(peerGroups).SendAsync("PresenceChanged", new
                    {
                        userId,
                        isOnline = false,
                        lastActiveAt = now
                    });
                }

                await _dbContext.Users
                    .Where(u => u.Id == userId)
                    .ExecuteUpdateAsync(s => s.SetProperty(u => u.LastActiveAt, now));

                var activeCallConvIds = _activeCalls.Values
                    .Where(c => c.CallerId == userId || c.CalleeId == userId)
                    .Select(c => c.ConversationId)
                    .Distinct()
                    .ToList();

                foreach (var convId in activeCallConvIds)
                {
                    if (_activeCalls.TryRemove(convId, out var session))
                    {
                        var callPeers = await GetAuthorizedPeerIdsAsync(convId, userId, checkBlock: false);
                        if (callPeers.Count > 0)
                        {
                            await Clients.Groups(callPeers.Select(GetUserGroupName).ToList()).SendAsync("CallEnded", new
                            {
                                conversationId = convId,
                                endedBy = userId
                            });
                        }

                        var summary = BuildCallHistorySummary(session);
                        await SaveAndBroadcastCallHistoryAsync(convId, summary);
                    }
                }
            }

            _logger.LogInformation("User {UserId} disconnected", userId);
        }

        await base.OnDisconnectedAsync(exception);
    }

    /// <summary>
    /// Báo trạng thái đang soạn tin
    /// </summary>
    public async Task Typing(Guid conversationId)
    {
        var userId = Context.User.GetUserId();
        if (userId == Guid.Empty) return;

        var memberIds = await GetAuthorizedPeerIdsAsync(conversationId, userId);
        if (memberIds.Count > 0)
        {
            var senderName = Context.User.GetDisplayName();
            await Clients.Groups(memberIds.Select(GetUserGroupName).ToList())
                .SendAsync("UserTyping", new { conversationId, userId, senderName });
        }
    }

    /// <summary>
    /// Đánh dấu đã đọc tin nhắn mới nhất trong hội thoại
    /// </summary>
    public async Task MarkAsRead(Guid conversationId, Guid? lastMessageId)
    {
        var userId = Context.User.GetUserId();
        if (!await IsActiveUserAsync(userId)) return;

        var member = await _dbContext.ConversationMembers
            .Include(m => m.LastReadMessage)
            .FirstOrDefaultAsync(m =>
                m.ConversationId == conversationId &&
                m.UserId == userId &&
                m.LeftAt == null);

        if (member == null) return;

        var messages = _dbContext.Messages
            .Where(m => m.ConversationId == conversationId);

        var message = lastMessageId.HasValue
            ? await messages.FirstOrDefaultAsync(m => m.Id == lastMessageId.Value)
            : await messages.OrderByDescending(m => m.CreatedAt).ThenByDescending(m => m.Id)
                .FirstOrDefaultAsync();

        if (message == null) return;

        // Không cập nhật nếu tin nhắn đã được đọc
        if (member.LastReadMessageId == message.Id) return;

        // Không cho trạng thái đọc quay về tin nhắn cũ
        if (member.LastReadMessage != null &&
            member.LastReadMessage.CreatedAt > message.CreatedAt)
        {
            return;
        }

        member.LastReadMessageId = message.Id;
        member.LastReadAt = DateTimeOffset.UtcNow;

        await _dbContext.SaveChangesAsync();

        var memberIds = await _dbContext.ConversationMembers
            .Where(m => m.ConversationId == conversationId
                && m.LeftAt == null
                && m.UserId != userId)
            .Select(m => m.UserId)
            .ToListAsync();

        if (memberIds.Count > 0)
        {
            await Clients.Groups(memberIds.Select(GetUserGroupName).ToList())
                .SendAsync("MessageSeen", new
                {
                    conversationId,
                    userId,
                    lastMessageId = message.Id,
                    seenAt = member.LastReadAt
                });
        }
    }

    /// <summary>
    /// Gửi tin nhắn tức thời qua SignalR WebSocket (ủy quyền tập trung về ChatService)
    /// </summary>
    public async Task SendMessage(Guid conversationId, string content, Guid? replyToId = null)
    {
        var userId = Context.User.GetUserId();
        if (userId == Guid.Empty) return;

        var chatService = _serviceProvider.GetRequiredService<IChatService>();
        var result = await chatService.SendTextMessageAsync(conversationId, userId, content, replyToId);
        if (!result.Success)
        {
            await Clients.Caller.SendAsync("ReceiveError", result.Message ?? "Không thể gửi tin nhắn.");
        }
    }

    // ==================== WEBRTC VOICE CALL SIGNALING ====================

    public async Task CallUser(Guid conversationId)
    {
        var callerId = Context.User.GetUserId();
        var peerIds = await GetAuthorizedPeerIdsAsync(conversationId, callerId);
        if (peerIds.Count == 0) return;

        var callerName = Context.User.GetDisplayName();
        _activeCalls[conversationId] = new ActiveCallSession
        {
            ConversationId = conversationId,
            CallerId = callerId,
            CallerName = callerName,
            CalleeId = peerIds.Count == 1 ? peerIds[0] : null,
            StartedAt = DateTimeOffset.UtcNow
        };

        await Clients.Groups(peerIds.Select(GetUserGroupName).ToList()).SendAsync("IncomingCall", new
        {
            conversationId,
            callerId,
            callerName
        });
    }

    public async Task AcceptCall(Guid conversationId, Guid callerId)
    {
        var accepterId = Context.User.GetUserId();
        var peerIds = await GetAuthorizedPeerIdsAsync(conversationId, accepterId);
        if (!peerIds.Contains(callerId)) return;

        if (_activeCalls.TryGetValue(conversationId, out var session))
        {
            lock (session)
            {
                session.CalleeId = accepterId;
                session.AcceptedAt ??= DateTimeOffset.UtcNow;
            }
        }
        else
        {
            var callerName = await _dbContext.Users.AsNoTracking()
                .Where(u => u.Id == callerId)
                .Select(u => u.DisplayName)
                .FirstOrDefaultAsync();
            var now = DateTimeOffset.UtcNow;
            _activeCalls[conversationId] = new ActiveCallSession
            {
                ConversationId = conversationId,
                CallerId = callerId,
                CallerName = callerName ?? "Thành viên",
                CalleeId = accepterId,
                StartedAt = now,
                AcceptedAt = now
            };
        }

        await Clients.Group(GetUserGroupName(callerId)).SendAsync("CallAccepted", new
        {
            conversationId,
            accepterId,
            accepterName = Context.User.GetDisplayName()
        });
    }

    public async Task RejectCall(Guid conversationId, Guid callerId, string? reason = null)
    {
        var rejecterId = Context.User.GetUserId();
        var peerIds = await GetAuthorizedPeerIdsAsync(conversationId, rejecterId);
        if (!peerIds.Contains(callerId)) return;

        await Clients.Group(GetUserGroupName(callerId)).SendAsync("CallRejected", new
        {
            conversationId,
            rejecterId,
            reason = reason ?? "Người nhận đã từ chối cuộc gọi."
        });

        if (_activeCalls.TryRemove(conversationId, out _))
        {
            await SaveAndBroadcastCallHistoryAsync(conversationId, "📞 Cuộc gọi thoại bị từ chối");
        }
    }

    public async Task EndCall(Guid conversationId)
    {
        var userId = Context.User.GetUserId();
        var peerIds = await GetAuthorizedPeerIdsAsync(conversationId, userId, checkBlock: false);
        if (peerIds.Count > 0)
        {
            await Clients.Groups(peerIds.Select(GetUserGroupName).ToList()).SendAsync("CallEnded", new
            {
                conversationId,
                endedBy = userId
            });
        }

        if (_activeCalls.TryRemove(conversationId, out var session))
        {
            var summary = BuildCallHistorySummary(session);
            await SaveAndBroadcastCallHistoryAsync(conversationId, summary);
        }
    }

    private static string BuildCallHistorySummary(ActiveCallSession session)
    {
        if (session.AcceptedAt.HasValue)
        {
            var duration = DateTimeOffset.UtcNow - session.AcceptedAt.Value;
            return $"📞 Cuộc gọi thoại đã kết thúc • {FormatCallDuration(duration)}";
        }

        return $"📞 Cuộc gọi nhỡ từ {session.CallerName}";
    }

    public static string FormatCallDuration(TimeSpan duration)
    {
        if (duration < TimeSpan.Zero)
        {
            duration = TimeSpan.Zero;
        }

        if (duration.TotalMinutes < 1)
        {
            var secs = Math.Max(1, (int)Math.Round(duration.TotalSeconds));
            return $"{secs} giây";
        }

        if (duration.TotalHours < 1)
        {
            return $"{(int)duration.TotalMinutes} phút {duration.Seconds:D2} giây";
        }

        return $"{(int)duration.TotalHours} giờ {duration.Minutes:D2} phút {duration.Seconds:D2} giây";
    }

    private async Task SaveAndBroadcastCallHistoryAsync(Guid conversationId, string content)
    {
        var conv = await _dbContext.Conversations.FirstOrDefaultAsync(c => c.Id == conversationId);
        if (conv == null) return;

        var now = DateTimeOffset.UtcNow;
        var sysMsg = new Message
        {
            Id = Guid.NewGuid(),
            ConversationId = conversationId,
            SenderId = null, // Bắt buộc NULL cho tin nhắn System (chk_message_sender_type)
            Content = content,
            MessageType = "System",
            CreatedAt = now
        };

        _dbContext.Messages.Add(sysMsg);
        conv.LastMessageId = sysMsg.Id;
        conv.UpdatedAt = now;
        await _dbContext.SaveChangesAsync();

        var memberGroups = (await _dbContext.ConversationMembers
                .Where(m => m.ConversationId == conversationId && m.LeftAt == null)
                .Select(m => m.UserId)
                .ToListAsync())
            .Select(GetUserGroupName)
            .ToList();

        if (memberGroups.Count > 0)
        {
            await Clients.Groups(memberGroups).SendAsync("ReceiveMessage", new
            {
                id = sysMsg.Id,
                conversationId,
                senderId = (Guid?)null,
                senderName = "Hệ thống",
                content = sysMsg.Content,
                messageType = "System",
                createdAt = now.ToOffset(TimeSpan.FromHours(7)).ToString("HH:mm")
            });
        }
    }

    public async Task SendWebRtcSignal(Guid conversationId, string signalJson)
    {
        var userId = Context.User.GetUserId();
        if (string.IsNullOrWhiteSpace(signalJson)) return;

        var peerIds = await GetAuthorizedPeerIdsAsync(conversationId, userId);
        if (peerIds.Count > 0)
        {
            await Clients.Groups(peerIds.Select(GetUserGroupName).ToList()).SendAsync("ReceiveWebRtcSignal", new
            {
                conversationId,
                senderId = userId,
                signalJson
            });
        }
    }

    public static string GetUserGroupName(Guid userId) => $"user:{userId}";
    public static string GetConversationGroupName(Guid conversationId) => $"conv:{conversationId}";
}
