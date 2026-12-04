using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using ZaloClone.Data;
using ZaloClone.Hubs;
using ZaloClone.Infrastructure;
using ZaloClone.Models.Entities;
using ZaloClone.Services.Storage;

namespace ZaloClone.Services.Group;

public class GroupService : IGroupService
{
    /// <summary>Số thành viên tối thiểu ngoài người tạo khi tạo nhóm (tổng cộng ≥ 3).</summary>
    public const int MinOtherMembersOnCreate = 2;

    private readonly AppDbContext _context;
    private readonly IFileStorageService _storageService;
    private readonly IHubContext<ChatHub> _hubContext;
    private readonly ILogger<GroupService> _logger;

    public GroupService(
        AppDbContext context,
        IFileStorageService storageService,
        IHubContext<ChatHub> hubContext,
        ILogger<GroupService> logger)
    {
        _context = context;
        _storageService = storageService;
        _hubContext = hubContext;
        _logger = logger;
    }

    public async Task<ApiResponse<GroupDetailDto>> CreateGroupAsync(string title, Guid creatorId, List<Guid> memberIds, IFormFile? avatarFile = null)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return ApiResponse<GroupDetailDto>.Fail("Tên nhóm không được để trống.");
        }

        var trimmedTitle = title.Trim();
        if (trimmedTitle.Length > 150)
        {
            return ApiResponse<GroupDetailDto>.Fail("Tên nhóm không được vượt quá 150 ký tự.");
        }

        var creator = await _context.Users.FindAsync(creatorId);
        if (creator == null || creator.IsDeleted || creator.IsLocked)
        {
            return ApiResponse<GroupDetailDto>.Fail("Người tạo nhóm không hợp lệ.");
        }

        // Mục 11: Nhóm phải có ít nhất 3 thành viên (người tạo + tối thiểu 2 người khác).
        // Chỉ tính những người tồn tại, chưa bị xóa, là bạn bè và không có quan hệ chặn với người tạo.
        var candidateIds = (memberIds ?? new List<Guid>()).Distinct().Where(id => id != creatorId).ToList();
        var eligibleIds = await FilterEligibleInviteesAsync(creatorId, candidateIds);
        if (eligibleIds.Count < MinOtherMembersOnCreate)
        {
            return ApiResponse<GroupDetailDto>.Fail(
                $"Nhóm cần ít nhất 3 thành viên (bạn và tối thiểu {MinOtherMembersOnCreate} người bạn khác). Hiện chỉ có {eligibleIds.Count} người hợp lệ được chọn.");
        }

        string? avatarUrl = null;
        if (avatarFile != null && avatarFile.Length > 0)
        {
            try
            {
                var storageKey = await _storageService.SaveFileAsync(avatarFile, "groups");
                avatarUrl = _storageService.GetRelativeUrl(storageKey);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Không thể lưu ảnh đại diện nhóm: {Message}", ex.Message);
            }
        }

        var now = DateTimeOffset.UtcNow;
        var group = new Conversation
        {
            Id = Guid.NewGuid(),
            IsGroup = true,
            Title = trimmedTitle,
            AvatarUrl = avatarUrl,
            CreatedById = creatorId,
            CreatedAt = now,
            UpdatedAt = now
        };

        _context.Conversations.Add(group);

        // Thêm người tạo làm Trưởng nhóm (Admin)
        var members = new List<ConversationMember>
        {
            new ConversationMember
            {
                Id = Guid.NewGuid(),
                ConversationId = group.Id,
                UserId = creatorId,
                Role = "Admin",
                JoinedAt = now
            }
        };

        // Thêm các thành viên được chọn
        var existingUsers = await _context.Users
            .Where(u => eligibleIds.Contains(u.Id) && !u.IsDeleted)
            .ToListAsync();

        foreach (var user in existingUsers)
        {
            members.Add(new ConversationMember
            {
                Id = Guid.NewGuid(),
                ConversationId = group.Id,
                UserId = user.Id,
                Role = "Member",
                JoinedAt = now
            });
        }

        _context.ConversationMembers.AddRange(members);

        // Lưu nhóm + thành viên trước: nếu lưu chung với tin nhắn hệ thống thì EF báo vòng phụ thuộc
        // (Conversation.LastMessageId ↔ Message.ConversationId) và trigger DB yêu cầu thành viên đã tồn tại.
        await _context.SaveChangesAsync();

        // Tin nhắn hệ thống thông báo tạo nhóm
        var sysMsg = new Message
        {
            Id = Guid.NewGuid(),
            ConversationId = group.Id,
            SenderId = null, // tin hệ thống: DB bắt buộc sender_id NULL (chk_message_sender_type)
            Content = $"{creator.DisplayName} đã tạo nhóm \"{group.Title}\"",
            MessageType = "System",
            CreatedAt = now
        };
        _context.Messages.Add(sysMsg);
        group.LastMessageId = sysMsg.Id;

        await _context.SaveChangesAsync();

        var detail = new GroupDetailDto
        {
            Id = group.Id,
            Title = group.Title,
            AvatarUrl = group.AvatarUrl,
            MemberCount = members.Count,
            CreatedById = creatorId,
            CreatedAt = group.CreatedAt,
            Members = members.Select(m => new GroupMemberDto
            {
                UserId = m.UserId,
                DisplayName = m.UserId == creatorId ? creator.DisplayName : existingUsers.First(u => u.Id == m.UserId).DisplayName,
                AvatarUrl = m.UserId == creatorId ? creator.AvatarUrl : existingUsers.First(u => u.Id == m.UserId).AvatarUrl,
                Role = m.Role,
                JoinedAt = m.JoinedAt
            }).ToList()
        };

        // Thông báo cho các thành viên qua SignalR
        foreach (var m in members)
        {
            await _hubContext.Clients.Group(ChatHub.GetUserGroupName(m.UserId))
                .SendAsync("GroupCreated", new
                {
                    groupId = group.Id,
                    title = group.Title,
                    avatarUrl = group.AvatarUrl
                });
        }

        return ApiResponse<GroupDetailDto>.Ok(detail, "Tạo nhóm thành công.");
    }

    public async Task<ApiResponse> AddMembersAsync(Guid groupId, Guid actorId, List<Guid> newMemberIds)
    {
        var group = await _context.Conversations.FirstOrDefaultAsync(c => c.Id == groupId && c.IsGroup);
        if (group == null)
        {
            return ApiResponse.Fail("Không tìm thấy nhóm trò chuyện.");
        }

        // Mục 16: Chỉ trưởng nhóm (Role == "Admin") mới được thêm thành viên
        var actorMember = await _context.ConversationMembers
            .FirstOrDefaultAsync(m => m.ConversationId == groupId && m.UserId == actorId && m.LeftAt == null);
        if (actorMember == null)
        {
            return ApiResponse.Fail("Bạn không phải thành viên của nhóm này.");
        }
        if (actorMember.Role != "Admin")
        {
            return ApiResponse.Fail("Chỉ trưởng nhóm mới có quyền thêm thành viên.");
        }

        var actor = await _context.Users.FindAsync(actorId);
        var currentMemberIds = await _context.ConversationMembers
            .Where(m => m.ConversationId == groupId && m.LeftAt == null)
            .Select(m => m.UserId)
            .ToListAsync();

        var toAddIds = (newMemberIds ?? new List<Guid>()).Distinct()
            .Where(id => id != actorId)
            .Except(currentMemberIds)
            .ToList();
        if (!toAddIds.Any())
        {
            return ApiResponse.Fail("Các thành viên này đã có trong nhóm.");
        }

        // Người được thêm phải là bạn bè của trưởng nhóm và không có quan hệ chặn
        var eligibleIds = await FilterEligibleInviteesAsync(actorId, toAddIds);
        if (!eligibleIds.Any())
        {
            return ApiResponse.Fail("Chỉ có thể thêm bạn bè chưa bị chặn vào nhóm.");
        }

        var usersToAdd = await _context.Users
            .Where(u => eligibleIds.Contains(u.Id) && !u.IsDeleted)
            .ToListAsync();

        // Người từng rời / bị xóa khỏi nhóm: kích hoạt lại bản ghi cũ thay vì tạo trùng
        var previousRecords = await _context.ConversationMembers
            .Where(m => m.ConversationId == groupId && eligibleIds.Contains(m.UserId) && m.LeftAt != null)
            .ToListAsync();

        var now = DateTimeOffset.UtcNow;
        foreach (var user in usersToAdd)
        {
            var previous = previousRecords.FirstOrDefault(m => m.UserId == user.Id);
            if (previous != null)
            {
                previous.LeftAt = null;
                previous.Role = "Member";
                previous.JoinedAt = now;
                continue;
            }

            _context.ConversationMembers.Add(new ConversationMember
            {
                Id = Guid.NewGuid(),
                ConversationId = groupId,
                UserId = user.Id,
                Role = "Member",
                JoinedAt = now
            });
        }

        var names = string.Join(", ", usersToAdd.Select(u => u.DisplayName));
        var sysMsg = new Message
        {
            Id = Guid.NewGuid(),
            ConversationId = groupId,
            SenderId = null, // tin hệ thống: DB bắt buộc sender_id NULL (chk_message_sender_type)
            Content = $"{actor?.DisplayName ?? "Thành viên"} đã thêm {names} vào nhóm.",
            MessageType = "System",
            CreatedAt = now
        };
        _context.Messages.Add(sysMsg);
        group.LastMessageId = sysMsg.Id;
        group.UpdatedAt = now;

        await _context.SaveChangesAsync();

        // Gửi theo nhóm user (không theo nhóm conv) để thành viên mới — kết nối của họ
        // chưa nằm trong group "conv:{id}" — cũng nhận được ngay không cần F5.
        var addedIds = usersToAdd.Select(u => u.Id).ToList();
        var allMemberGroups = currentMemberIds.Concat(addedIds)
            .Distinct()
            .Select(ChatHub.GetUserGroupName)
            .ToList();

        await _hubContext.Clients.Groups(allMemberGroups)
            .SendAsync("ReceiveMessage", new
            {
                id = sysMsg.Id,
                conversationId = groupId,
                senderId = (Guid?)null,
                senderName = "Hệ thống",
                content = sysMsg.Content,
                messageType = "System",
                createdAt = sysMsg.CreatedAt.ToOffset(TimeSpan.FromHours(7)).ToString("HH:mm")
            });

        // Thành viên mới thấy nhóm xuất hiện ở Cột 2 ngay lập tức
        await _hubContext.Clients.Groups(addedIds.Select(ChatHub.GetUserGroupName).ToList())
            .SendAsync("GroupCreated", new
            {
                groupId = group.Id,
                title = group.Title,
                avatarUrl = group.AvatarUrl,
                lastMessage = sysMsg.Content
            });

        var skipped = toAddIds.Count - usersToAdd.Count;
        return ApiResponse.Ok(skipped > 0
            ? $"Đã thêm {usersToAdd.Count} thành viên. Bỏ qua {skipped} người không phải bạn bè hoặc đã bị chặn."
            : "Đã thêm thành viên vào nhóm.");
    }

    public async Task<ApiResponse> RemoveMemberAsync(Guid groupId, Guid actorId, Guid memberId)
    {
        var group = await _context.Conversations.FirstOrDefaultAsync(c => c.Id == groupId && c.IsGroup);
        if (group == null) return ApiResponse.Fail("Không tìm thấy nhóm.");

        var actorMember = await _context.ConversationMembers
            .FirstOrDefaultAsync(m => m.ConversationId == groupId && m.UserId == actorId && m.LeftAt == null);
        if (actorMember == null || actorMember.Role != "Admin")
        {
            return ApiResponse.Fail("Chỉ trưởng nhóm mới có quyền xóa thành viên.");
        }

        if (memberId == actorId)
        {
            return ApiResponse.Fail("Trưởng nhóm không thể tự xóa chính mình. Hãy dùng chức năng Rời nhóm hoặc Giải tán nhóm.");
        }

        var targetMember = await _context.ConversationMembers
            .Include(m => m.User)
            .FirstOrDefaultAsync(m => m.ConversationId == groupId && m.UserId == memberId && m.LeftAt == null);

        if (targetMember == null)
        {
            return ApiResponse.Fail("Thành viên không tồn tại trong nhóm.");
        }

        var now = DateTimeOffset.UtcNow;
        targetMember.LeftAt = now;

        var sysMsg = new Message
        {
            Id = Guid.NewGuid(),
            ConversationId = groupId,
            SenderId = null, // tin hệ thống: DB bắt buộc sender_id NULL (chk_message_sender_type)
            Content = $"{targetMember.User.DisplayName} đã bị xóa khỏi nhóm.",
            MessageType = "System",
            CreatedAt = now
        };
        _context.Messages.Add(sysMsg);
        group.LastMessageId = sysMsg.Id;
        group.UpdatedAt = now;

        await _context.SaveChangesAsync();

        // #29: báo real-time cho những người còn lại và cho người bị xóa
        var remainingGroups = await _context.ConversationMembers
            .Where(m => m.ConversationId == groupId && m.LeftAt == null)
            .Select(m => m.UserId)
            .ToListAsync();
        await _hubContext.Clients.Groups(remainingGroups.Select(ChatHub.GetUserGroupName).ToList())
            .SendAsync("ReceiveMessage", new
            {
                id = sysMsg.Id,
                conversationId = groupId,
                senderId = (Guid?)null,
                senderName = "Hệ thống",
                content = sysMsg.Content,
                messageType = "System",
                createdAt = sysMsg.CreatedAt.ToOffset(TimeSpan.FromHours(7)).ToString("HH:mm")
            });
        await _hubContext.Clients.Group(ChatHub.GetUserGroupName(memberId))
            .SendAsync("MemberRemoved", new { conversationId = groupId, title = group.Title });

        return ApiResponse.Ok("Đã xóa thành viên khỏi nhóm.");
    }

    public async Task<ApiResponse> LeaveGroupAsync(Guid groupId, Guid memberId, Guid? newAdminUserId = null)
    {
        var group = await _context.Conversations.FirstOrDefaultAsync(c => c.Id == groupId && c.IsGroup);
        if (group == null) return ApiResponse.Fail("Không tìm thấy nhóm trò chuyện.");

        var member = await _context.ConversationMembers
            .Include(m => m.User)
            .FirstOrDefaultAsync(m => m.ConversationId == groupId && m.UserId == memberId && m.LeftAt == null);

        if (member == null) return ApiResponse.Fail("Bạn không phải thành viên nhóm này.");

        var now = DateTimeOffset.UtcNow;
        ConversationMember? promotedMember = null;

        if (member.Role == "Admin")
        {
            var remainingMembers = await _context.ConversationMembers
                .Include(m => m.User)
                .Where(m => m.ConversationId == groupId && m.UserId != memberId && m.LeftAt == null)
                .OrderBy(m => m.JoinedAt)
                .ToListAsync();

            if (!remainingMembers.Any())
            {
                return ApiResponse.Fail("Bạn là người cuối cùng trong nhóm. Vui lòng giải tán nhóm thay vì rời nhóm.");
            }

            if (newAdminUserId.HasValue && newAdminUserId.Value != Guid.Empty)
            {
                promotedMember = remainingMembers.FirstOrDefault(m => m.UserId == newAdminUserId.Value);
                if (promotedMember == null)
                {
                    return ApiResponse.Fail("Người được chọn nhận quyền trưởng nhóm không hợp lệ hoặc không còn trong nhóm.");
                }
            }
            else
            {
                // Tự động chuyển cho thành viên vào sớm nhất
                promotedMember = remainingMembers.First();
            }

            promotedMember.Role = "Admin";
            member.Role = "Member";
        }

        member.LeftAt = now;

        var leaveMsg = new Message
        {
            Id = Guid.NewGuid(),
            ConversationId = groupId,
            SenderId = null, // tin hệ thống: DB bắt buộc sender_id NULL (chk_message_sender_type)
            Content = $"{member.User.DisplayName} đã rời khỏi nhóm.",
            MessageType = "System",
            CreatedAt = now
        };
        _context.Messages.Add(leaveMsg);
        group.LastMessageId = leaveMsg.Id;
        group.UpdatedAt = now;

        Message? promoteMsg = null;
        if (promotedMember != null)
        {
            promoteMsg = new Message
            {
                Id = Guid.NewGuid(),
                ConversationId = groupId,
                SenderId = null, // tin hệ thống: DB bắt buộc sender_id NULL (chk_message_sender_type)
                Content = $"{promotedMember.User.DisplayName} đã trở thành trưởng nhóm.",
                MessageType = "System",
                CreatedAt = now.AddSeconds(1)
            };
            _context.Messages.Add(promoteMsg);
            group.LastMessageId = promoteMsg.Id;
        }

        await _context.SaveChangesAsync();

        // Gửi theo user group của người còn lại (người vừa rời không nhận nữa) — #29, #31
        var remainingUserGroups = (await _context.ConversationMembers
                .Where(m => m.ConversationId == groupId && m.LeftAt == null)
                .Select(m => m.UserId)
                .ToListAsync())
            .Select(ChatHub.GetUserGroupName)
            .ToList();

        await _hubContext.Clients.Groups(remainingUserGroups).SendAsync("ReceiveMessage", new
        {
            id = leaveMsg.Id,
            conversationId = groupId,
            senderId = (Guid?)null,
            senderName = "Hệ thống",
            content = leaveMsg.Content,
            messageType = "System",
            createdAt = leaveMsg.CreatedAt.ToOffset(TimeSpan.FromHours(7)).ToString("HH:mm")
        });

        if (promoteMsg != null && promotedMember != null)
        {
            await _hubContext.Clients.Groups(remainingUserGroups).SendAsync("ReceiveMessage", new
            {
                id = promoteMsg.Id,
                conversationId = groupId,
                senderId = (Guid?)null,
                senderName = "Hệ thống",
                content = promoteMsg.Content,
                messageType = "System",
                createdAt = promoteMsg.CreatedAt.ToOffset(TimeSpan.FromHours(7)).ToString("HH:mm")
            });

            // #31: báo trưởng nhóm mới để giao diện hiện ngay nút Thêm / Giải tán / Xóa thành viên
            await _hubContext.Clients.Groups(remainingUserGroups).SendAsync("GroupOwnerChanged", new
            {
                conversationId = groupId,
                newOwnerId = promotedMember.UserId
            });
        }

        return ApiResponse.Ok("Bạn đã rời khỏi nhóm.");
    }

    /// <summary>
    /// Mục 17: Giải tán nhóm — chỉ trưởng nhóm.
    /// Cách lưu trữ (không cần migration): đánh dấu LeftAt cho TẤT CẢ thành viên + 1 tin nhắn hệ thống.
    /// Vì mọi kiểm tra quyền gửi tin / xem tin / tải file đều yêu cầu LeftAt == null nên sau khi giải tán
    /// không ai gửi tin hay tải file của nhóm được nữa, và nhóm biến mất khỏi Cột 2.
    /// </summary>
    public async Task<ApiResponse> DisbandGroupAsync(Guid groupId, Guid actorId)
    {
        var group = await _context.Conversations.FirstOrDefaultAsync(c => c.Id == groupId && c.IsGroup);
        if (group == null) return ApiResponse.Fail("Không tìm thấy nhóm trò chuyện.");

        var activeMembers = await _context.ConversationMembers
            .Where(m => m.ConversationId == groupId && m.LeftAt == null)
            .ToListAsync();

        var actorMember = activeMembers.FirstOrDefault(m => m.UserId == actorId);
        if (actorMember == null || actorMember.Role != "Admin")
        {
            return ApiResponse.Fail("Chỉ trưởng nhóm mới có quyền giải tán nhóm.");
        }

        var actor = await _context.Users.FindAsync(actorId);
        var now = DateTimeOffset.UtcNow;

        var sysMsg = new Message
        {
            Id = Guid.NewGuid(),
            ConversationId = groupId,
            SenderId = null, // tin hệ thống: DB bắt buộc sender_id NULL (chk_message_sender_type)
            Content = $"{actor?.DisplayName ?? "Trưởng nhóm"} đã giải tán nhóm.",
            MessageType = "System",
            CreatedAt = now
        };
        _context.Messages.Add(sysMsg);
        group.LastMessageId = sysMsg.Id;
        group.UpdatedAt = now;

        foreach (var m in activeMembers)
        {
            m.LeftAt = now;
        }

        await _context.SaveChangesAsync();

        // Dọn dẹp file vật lý của nhóm (best-effort)
        try
        {
            var attachmentKeys = await _context.MessageAttachments
                .Where(a => a.Message.ConversationId == groupId)
                .Select(a => a.StorageKey)
                .ToListAsync();
            foreach (var key in attachmentKeys)
            {
                await _storageService.DeleteFileAsync(key);
            }
            if (!string.IsNullOrWhiteSpace(group.AvatarUrl) && group.AvatarUrl.StartsWith("/uploads/"))
            {
                await _storageService.DeleteFileAsync(group.AvatarUrl.TrimStart('/'));
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Không xóa hết tệp vật lý khi giải tán nhóm {GroupId}", groupId);
        }

        var memberGroups = activeMembers.Select(m => ChatHub.GetUserGroupName(m.UserId)).ToList();
        await _hubContext.Clients.Groups(memberGroups)
            .SendAsync("GroupDisbanded", new { conversationId = groupId });

        _logger.LogInformation("Group {GroupId} disbanded by {ActorId}", groupId, actorId);
        return ApiResponse.Ok("Đã giải tán nhóm.");
    }

    /// <summary>
    /// Lọc danh sách người được mời: chỉ giữ những người tồn tại, chưa bị xóa,
    /// là bạn bè của <paramref name="inviterId"/> và không có quan hệ chặn (2 chiều).
    /// </summary>
    private async Task<List<Guid>> FilterEligibleInviteesAsync(Guid inviterId, List<Guid> candidateIds)
    {
        if (candidateIds.Count == 0) return new List<Guid>();

        var friendIds = await _context.Friendships
            .Where(f => (f.UserId1 == inviterId && candidateIds.Contains(f.UserId2))
                     || (f.UserId2 == inviterId && candidateIds.Contains(f.UserId1)))
            .Select(f => f.UserId1 == inviterId ? f.UserId2 : f.UserId1)
            .ToListAsync();

        var blockedIds = await _context.UserBlocks
            .Where(b => (b.BlockerId == inviterId && candidateIds.Contains(b.BlockedId))
                     || (b.BlockedId == inviterId && candidateIds.Contains(b.BlockerId)))
            .Select(b => b.BlockerId == inviterId ? b.BlockedId : b.BlockerId)
            .ToListAsync();

        var activeUserIds = await _context.Users
            .Where(u => candidateIds.Contains(u.Id) && !u.IsDeleted && !u.IsLocked)
            .Select(u => u.Id)
            .ToListAsync();

        return candidateIds
            .Where(id => friendIds.Contains(id) && !blockedIds.Contains(id) && activeUserIds.Contains(id))
            .ToList();
    }

    public async Task<ApiResponse<GroupDetailDto>> GetGroupDetailsAsync(Guid groupId, Guid userId)
    {
        var isMember = await _context.ConversationMembers
            .AnyAsync(m => m.ConversationId == groupId && m.UserId == userId && m.LeftAt == null);
        if (!isMember) return ApiResponse<GroupDetailDto>.Fail("Không có quyền truy cập.");

        var group = await _context.Conversations
            .Include(c => c.Members.Where(m => m.LeftAt == null))
                .ThenInclude(m => m.User)
            .FirstOrDefaultAsync(c => c.Id == groupId && c.IsGroup);

        if (group == null) return ApiResponse<GroupDetailDto>.Fail("Không tìm thấy nhóm.");

        var dto = new GroupDetailDto
        {
            Id = group.Id,
            Title = group.Title ?? "Nhóm chat",
            AvatarUrl = group.AvatarUrl,
            MemberCount = group.Members.Count,
            CreatedById = group.CreatedById ?? Guid.Empty,
            CreatedAt = group.CreatedAt,
            Members = group.Members.Select(m => new GroupMemberDto
            {
                UserId = m.UserId,
                DisplayName = m.User.DisplayName,
                AvatarUrl = m.User.AvatarUrl,
                Role = m.Role,
                JoinedAt = m.JoinedAt
            }).ToList()
        };

        return ApiResponse<GroupDetailDto>.Ok(dto);
    }

    public async Task<ApiResponse<List<FriendOptionDto>>> GetFriendsForGroupInviteAsync(Guid userId, Guid? groupId = null)
    {
        HashSet<Guid> currentMembers = new();
        if (groupId.HasValue)
        {
            var isGroupMember = await _context.ConversationMembers
                .AnyAsync(m => m.ConversationId == groupId.Value && m.UserId == userId && m.LeftAt == null);
            if (!isGroupMember)
            {
                return ApiResponse<List<FriendOptionDto>>.Fail("Không có quyền truy cập danh sách thành viên nhóm.");
            }

            currentMembers = (await _context.ConversationMembers
                .Where(m => m.ConversationId == groupId.Value && m.LeftAt == null)
                .Select(m => m.UserId)
                .ToListAsync()).ToHashSet();
        }

        // Lấy danh sách bạn bè hợp lệ (không bị xóa, không bị khóa, không bị chặn)
        var friendships = await _context.Friendships
            .Where(f => f.UserId1 == userId || f.UserId2 == userId)
            .Include(f => f.User1)
            .Include(f => f.User2)
            .ToListAsync();

        var blockedIds = (await _context.UserBlocks
            .Where(b => b.BlockerId == userId || b.BlockedId == userId)
            .Select(b => b.BlockerId == userId ? b.BlockedId : b.BlockerId)
            .ToListAsync()).ToHashSet();

        var friends = friendships
            .Select(f => f.UserId1 == userId ? f.User2 : f.User1)
            .Where(u => !u.IsDeleted && !u.IsLocked && !blockedIds.Contains(u.Id))
            .ToList();

        var result = friends.Select(f => new FriendOptionDto
        {
            UserId = f.Id,
            DisplayName = f.DisplayName,
            Email = f.Email,
            AvatarUrl = f.AvatarUrl,
            IsAlreadyMember = currentMembers.Contains(f.Id)
        }).ToList();

        return ApiResponse<List<FriendOptionDto>>.Ok(result);
    }
}
