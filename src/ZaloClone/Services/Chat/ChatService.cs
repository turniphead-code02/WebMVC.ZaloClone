using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using ZaloClone.Data;
using ZaloClone.Hubs;
using ZaloClone.Infrastructure;
using ZaloClone.Models.Entities;
using ZaloClone.Models.ViewModels.Chat;
using ZaloClone.Services.Storage;

namespace ZaloClone.Services.Chat;

public class ChatService : IChatService
{
    private readonly AppDbContext _context;
    private readonly IFileStorageService _storageService;
    private readonly IHubContext<ChatHub> _hubContext;
    private readonly ILogger<ChatService> _logger;

    private static readonly TimeSpan VietnamOffset = TimeSpan.FromHours(7);
    private static readonly string[] AllowedImageExts = { ".jpg", ".jpeg", ".png", ".webp", ".gif" };
    private static readonly string[] AllowedFileExts = { ".pdf", ".docx", ".xlsx", ".pptx", ".zip", ".txt" };
    private static readonly HashSet<string> AllowedReactionEmojis = new(StringComparer.Ordinal) { "👍", "❤️", "😂", "😮", "😢", "🔥" };

    private static string FormatVietnamTime(DateTimeOffset dt) => dt.ToOffset(VietnamOffset).ToString("HH:mm");

    private static List<MessageReactionSummaryDto> BuildReactionSummaries(IEnumerable<MessageReaction> reactions, Guid currentUserId)
    {
        return reactions
            .GroupBy(r => r.Emoji)
            .Select(g => new MessageReactionSummaryDto
            {
                Emoji = g.Key,
                Count = g.Count(),
                ReactedByMe = g.Any(r => r.UserId == currentUserId),
                UserIds = g.Select(r => r.UserId).Distinct().ToList(),
                UserNames = g.Select(r => r.User?.DisplayName ?? "Người dùng").Distinct().ToList()
            })
            .OrderByDescending(x => x.Count)
            .ThenBy(x => x.Emoji, StringComparer.Ordinal)
            .ToList();
    }

    private static string NormalizeVietnamese(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        var decomposed = text.Trim().Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        foreach (var ch in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }
            sb.Append(ch == 'đ' ? 'd' : ch == 'Đ' ? 'D' : ch);
        }
        return sb.ToString().Normalize(NormalizationForm.FormC).ToLowerInvariant();
    }

    public ChatService(
        AppDbContext context,
        IFileStorageService storageService,
        IHubContext<ChatHub> hubContext,
        ILogger<ChatService> logger)
    {
        _context = context;
        _storageService = storageService;
        _hubContext = hubContext;
        _logger = logger;
    }

    public async Task<ApiResponse<List<MessageDto>>> GetMessagesAsync(Guid conversationId, Guid userId, int skip = 0, int take = 50)
    {
        var isMember = await _context.ConversationMembers
            .AnyAsync(m => m.ConversationId == conversationId && m.UserId == userId && m.LeftAt == null);

        if (!isMember)
        {
            return ApiResponse<List<MessageDto>>.Fail("Bạn không phải thành viên của cuộc trò chuyện này.");
        }

        var messages = await _context.Messages
            .Where(m => m.ConversationId == conversationId)
            .Include(m => m.Sender)
            .Include(m => m.Attachments)
            .OrderByDescending(m => m.CreatedAt)
            .Skip(skip)
            .Take(take)
            .Select(m => new MessageDto
            {
                Id = m.Id,
                SenderId = m.SenderId ?? Guid.Empty,
                SenderName = m.Sender != null ? m.Sender.DisplayName : "Hệ thống",
                SenderAvatar = m.Sender != null ? m.Sender.AvatarUrl : null,
                Content = m.IsRecalled ? "Tin nhắn đã được thu hồi" : (m.Content ?? ""),
                MessageType = m.IsRecalled ? "Recalled" : m.MessageType,
                CreatedAt = m.CreatedAt,
                FormattedTime = FormatVietnamTime(m.CreatedAt),
                IsSelf = m.SenderId == userId
            })
            .ToListAsync();
        messages.Reverse();

        return ApiResponse<List<MessageDto>>.Ok(messages);
    }

    private static AttachmentDto MapAttachmentDto(MessageAttachment a)
    {
        var fileType = a.FileType ?? string.Empty;
        return new AttachmentDto
        {
            Id = a.Id,
            FileName = a.FileName,
            FileType = fileType,
            FileSize = a.FileSize,
            FormattedSize = a.FileSize >= 1024 * 1024
                ? $"{a.FileSize / (1024 * 1024)} MB"
                : $"{Math.Max(1L, (a.FileSize + 1023) / 1024)} KB",
            StorageKey = a.StorageKey,
            IconClass = fileType.Contains("pdf") ? "bi-file-earmark-pdf text-danger" :
                        fileType.Contains("image") ? "bi-image text-success" :
                        fileType.Contains("word") ? "bi-file-earmark-word text-primary" : "bi-file-earmark-zip text-warning",
            BadgeColor = fileType.Contains("pdf") ? "danger" :
                         fileType.Contains("image") ? "success" :
                         fileType.Contains("word") ? "primary" : "warning"
        };
    }

    public async Task<ApiResponse<MessagePageResultDto>> GetMessagesWithMetaAsync(Guid conversationId, Guid userId, Guid? before = null, int take = 30)
    {
        var isMember = await _context.ConversationMembers
            .AnyAsync(m => m.ConversationId == conversationId && m.UserId == userId && m.LeftAt == null);

        if (!isMember)
        {
            return ApiResponse<MessagePageResultDto>.Fail("Bạn không phải thành viên của cuộc trò chuyện này.");
        }

        const int defaultTake = 30;
        const int maxTake = 100;
        int normalizedTake = take <= 0 ? defaultTake : Math.Min(take, maxTake);

        var query = _context.Messages
            .AsNoTracking()
            .Where(m => m.ConversationId == conversationId);

        if (before.HasValue)
        {
            var anchor = await _context.Messages
                .AsNoTracking()
                .Where(m => m.Id == before.Value && m.ConversationId == conversationId)
                .Select(m => new { m.Id, m.CreatedAt })
                .FirstOrDefaultAsync();

            if (anchor == null)
            {
                return ApiResponse<MessagePageResultDto>.Fail("Không tìm thấy tin nhắn mốc để tải lịch sử cũ hơn.");
            }

            query = query.Where(m =>
                m.CreatedAt < anchor.CreatedAt ||
                (m.CreatedAt == anchor.CreatedAt && m.Id.CompareTo(anchor.Id) < 0));
        }

        var rawList = await query
            .Include(m => m.Sender)
            .Include(m => m.Attachments)
            .Include(m => m.Reactions)
                .ThenInclude(r => r.User)
            .Include(m => m.ReplyTo)
                .ThenInclude(r => r!.Sender)
            .OrderByDescending(m => m.CreatedAt)
            .ThenByDescending(m => m.Id)
            .Take(normalizedTake + 1)
            .ToListAsync();

        bool hasMore = rawList.Count > normalizedTake;
        if (hasMore)
        {
            rawList.RemoveAt(rawList.Count - 1);
        }

        rawList.Reverse();

        var messages = rawList.Select(m => new ChatMessageDetailDto
        {
            Id = m.Id,
            SenderId = m.SenderId ?? Guid.Empty,
            SenderName = m.Sender != null ? m.Sender.DisplayName : "Hệ thống",
            SenderAvatar = m.Sender != null ? m.Sender.AvatarUrl : null,
            Content = m.IsRecalled ? "Tin nhắn đã được thu hồi" : (m.Content ?? ""),
            MessageType = m.IsRecalled ? "Recalled" : m.MessageType,
            CreatedAt = m.CreatedAt,
            FormattedTime = FormatVietnamTime(m.CreatedAt),
            IsSelf = m.SenderId == userId,
            ReplyToId = m.ReplyToId,
            ReplyToSenderName = m.ReplyTo != null
                ? (m.ReplyTo.Sender != null ? m.ReplyTo.Sender.DisplayName : "Hệ thống")
                : null,
            ReplyToContent = m.ReplyTo != null
                ? (m.ReplyTo.IsRecalled ? "Tin nhắn đã được thu hồi" : (m.ReplyTo.Content ?? ""))
                : null,
            IsPinned = m.IsPinned && !m.IsRecalled,
            Attachments = m.IsRecalled
                ? new List<AttachmentDto>()
                : m.Attachments.OrderBy(a => a.CreatedAt).Select(MapAttachmentDto).ToList(),
            Reactions = m.IsRecalled
                ? new List<MessageReactionSummaryDto>()
                : BuildReactionSummaries(m.Reactions, userId)
        })
        .ToList();

        PinnedMessageDto? pinned = null;
        if (!before.HasValue)
        {
            pinned = await _context.Messages
                .AsNoTracking()
                .Where(m => m.ConversationId == conversationId && m.IsPinned && !m.IsRecalled)
                .OrderByDescending(m => m.PinnedAt)
                .Select(m => new PinnedMessageDto
                {
                    MessageId = m.Id,
                    SenderName = m.Sender != null ? m.Sender.DisplayName : "Hệ thống",
                    Content = m.Content ?? ""
                })
                .FirstOrDefaultAsync();
        }

        return ApiResponse<MessagePageResultDto>.Ok(new MessagePageResultDto
        {
            Messages = messages,
            HasMore = hasMore,
            PinnedMessage = pinned
        });
    }

    /// <summary>
    /// Nhóm SignalR "user:{id}" của các thành viên đang còn trong hội thoại.
    /// Dùng thay cho "conv:{id}" (chỉ được gán lúc kết nối) để thành viên vừa được thêm
    /// cũng nhận sự kiện và người đã rời/bị xóa không còn nhận nữa (#29, #30).
    /// </summary>
    private async Task<List<string>> GetActiveMemberUserGroupsAsync(Guid conversationId)
    {
        var memberIds = await _context.ConversationMembers
            .Where(m => m.ConversationId == conversationId && m.LeftAt == null)
            .Select(m => m.UserId)
            .ToListAsync();
        return memberIds.Select(ChatHub.GetUserGroupName).ToList();
    }

    private async Task<(bool Allowed, string? Error, List<Guid> MemberIds)> ValidateSendPermissionAsync(Guid conversationId, Guid senderId)
    {
        var senderActive = await _context.Users.AsNoTracking()
            .AnyAsync(u => u.Id == senderId && !u.IsDeleted && !u.IsLocked && !u.MustChangePassword);
        if (!senderActive)
        {
            return (false, "Tài khoản của bạn không có quyền thực hiện thao tác này.", new List<Guid>());
        }

        var activeMemberIds = await _context.ConversationMembers
            .Where(m => m.ConversationId == conversationId && m.LeftAt == null)
            .Select(m => m.UserId)
            .ToListAsync();

        if (!activeMemberIds.Contains(senderId))
        {
            return (false, "Bạn không phải thành viên của cuộc trò chuyện này.", activeMemberIds);
        }

        var conv = await _context.Conversations
            .Include(c => c.DirectConversation)
            .FirstOrDefaultAsync(c => c.Id == conversationId);
        if (conv != null && !conv.IsGroup && conv.DirectConversation != null)
        {
            var u1 = conv.DirectConversation.UserId1;
            var u2 = conv.DirectConversation.UserId2;
            var isBlocked = await _context.UserBlocks.AnyAsync(b =>
                (b.BlockerId == u1 && b.BlockedId == u2) ||
                (b.BlockerId == u2 && b.BlockedId == u1));
            if (isBlocked)
            {
                return (false, "Không thể gửi tin nhắn do một trong hai người đã chặn nhau.", activeMemberIds);
            }
        }

        return (true, null, activeMemberIds);
    }

    public async Task<ApiResponse<MessageDto>> SendTextMessageAsync(Guid conversationId, Guid senderId, string content, Guid? replyToId = null)
    {
        if (string.IsNullOrWhiteSpace(content))
        {
            return ApiResponse<MessageDto>.Fail("Nội dung tin nhắn không được để trống.");
        }

        var trimmed = content.Trim();
        if (trimmed.Length > 4000)
        {
            return ApiResponse<MessageDto>.Fail("Tin nhắn không được vượt quá 4.000 ký tự.");
        }

        var perm = await ValidateSendPermissionAsync(conversationId, senderId);
        if (!perm.Allowed)
        {
            return ApiResponse<MessageDto>.Fail(perm.Error ?? "Không có quyền gửi tin nhắn.");
        }

        Message? replyMsg = null;
        if (replyToId.HasValue)
        {
            replyMsg = await _context.Messages
                .Include(m => m.Sender)
                .FirstOrDefaultAsync(m => m.Id == replyToId.Value && m.ConversationId == conversationId);
        }

        var sender = await _context.Users.FindAsync(senderId);
        var now = DateTimeOffset.UtcNow;

        // Chống gửi trùng 2 request giống hệt nhau trong cùng < 800ms (vd: lỗi IME/double-click)
        var duplicateCutoff = now.AddMilliseconds(-800);
        var existingDuplicate = await _context.Messages
            .AsNoTracking()
            .Where(m => m.ConversationId == conversationId
                     && m.SenderId == senderId
                     && m.MessageType == "Text"
                     && m.Content == trimmed
                     && m.ReplyToId == replyToId
                     && !m.IsRecalled
                     && m.CreatedAt >= duplicateCutoff)
            .OrderByDescending(m => m.CreatedAt)
            .FirstOrDefaultAsync();

        if (existingDuplicate != null)
        {
            return ApiResponse<MessageDto>.Ok(new MessageDto
            {
                Id = existingDuplicate.Id,
                SenderId = senderId,
                SenderName = sender?.DisplayName ?? "Người dùng",
                SenderAvatar = sender?.AvatarUrl,
                Content = existingDuplicate.Content ?? trimmed,
                MessageType = existingDuplicate.MessageType,
                CreatedAt = existingDuplicate.CreatedAt,
                FormattedTime = FormatVietnamTime(existingDuplicate.CreatedAt),
                IsSelf = true
            }, "Gửi tin nhắn thành công.");
        }

        var message = new Message
        {
            Id = Guid.NewGuid(),
            ConversationId = conversationId,
            SenderId = senderId,
            Content = trimmed,
            MessageType = "Text",
            ReplyToId = replyMsg?.Id,
            CreatedAt = now
        };

        _context.Messages.Add(message);

        var conv = await _context.Conversations.FindAsync(conversationId);
        if (conv != null)
        {
            conv.LastMessageId = message.Id;
            conv.UpdatedAt = now;
        }

        await _context.SaveChangesAsync();

        var replySenderName = replyMsg != null ? (replyMsg.Sender?.DisplayName ?? "Hệ thống") : null;
        var replyContent = replyMsg != null
            ? (replyMsg.IsRecalled ? "Tin nhắn đã được thu hồi" : (replyMsg.Content ?? ""))
            : null;

        var dto = new MessageDto
        {
            Id = message.Id,
            SenderId = senderId,
            SenderName = sender?.DisplayName ?? "Người dùng",
            SenderAvatar = sender?.AvatarUrl,
            Content = message.Content,
            MessageType = message.MessageType,
            CreatedAt = message.CreatedAt,
            FormattedTime = FormatVietnamTime(message.CreatedAt),
            IsSelf = true
        };

        await _hubContext.Clients.Groups(perm.MemberIds.Select(ChatHub.GetUserGroupName).ToList())
            .SendAsync("ReceiveMessage", new
            {
                id = message.Id,
                conversationId = conversationId,
                senderId = senderId,
                senderName = dto.SenderName,
                senderAvatar = dto.SenderAvatar ?? "",
                content = message.Content,
                messageType = message.MessageType,
                replyToId = message.ReplyToId,
                replyToSenderName = replySenderName,
                replyToContent = replyContent,
                isPinned = false,
                createdAt = dto.FormattedTime
            });

        return ApiResponse<MessageDto>.Ok(dto, "Gửi tin nhắn thành công.");
    }

    public async Task<ApiResponse<MessageDto>> SendFileAttachmentAsync(Guid conversationId, Guid senderId, IFormFile file, Guid? replyToId = null)
    {
        if (file == null || file.Length == 0)
        {
            return ApiResponse<MessageDto>.Fail("File không hợp lệ hoặc rỗng.");
        }

        var perm = await ValidateSendPermissionAsync(conversationId, senderId);
        if (!perm.Allowed)
        {
            return ApiResponse<MessageDto>.Fail(perm.Error ?? "Bạn không có quyền gửi file vào hội thoại này.");
        }

        var ext = Path.GetExtension(file.FileName).ToLowerInvariant();
        bool isImage = AllowedImageExts.Contains(ext);
        bool isDoc = AllowedFileExts.Contains(ext);

        if (!isImage && !isDoc)
        {
            return ApiResponse<MessageDto>.Fail("Định dạng không hỗ trợ. Chỉ chấp nhận ảnh (.jpg, .jpeg, .png, .gif, .webp) hoặc tệp (.pdf, .docx, .xlsx, .pptx, .zip, .txt).");
        }

        long maxBytes = isImage ? 10L * 1024 * 1024 : 50L * 1024 * 1024;
        if (file.Length > maxBytes)
        {
            return ApiResponse<MessageDto>.Fail(isImage
                ? "Dung lượng ảnh vượt quá giới hạn 10 MB."
                : "Dung lượng file đính kèm vượt quá giới hạn 50 MB.");
        }

        var safeFileName = Path.GetFileName(file.FileName);
        if (string.IsNullOrWhiteSpace(safeFileName))
        {
            safeFileName = $"file{ext}";
        }
        if (safeFileName.Length > 255)
        {
            var baseName = Path.GetFileNameWithoutExtension(safeFileName);
            var maxBaseLen = Math.Max(1, 255 - ext.Length);
            safeFileName = (baseName.Length > maxBaseLen ? baseName[..maxBaseLen] : baseName) + ext;
        }

        var safeContentType = "application/octet-stream";
        if (!string.IsNullOrWhiteSpace(file.ContentType) &&
            file.ContentType.Length <= 100 &&
            System.Net.Http.Headers.MediaTypeHeaderValue.TryParse(file.ContentType, out var parsedType) &&
            !string.IsNullOrWhiteSpace(parsedType.MediaType))
        {
            safeContentType = parsedType.MediaType;
        }

        string category = isImage ? "chat-images" : "chat-files";

        string storageKey;
        try
        {
            storageKey = await _storageService.SaveFileAsync(file, category);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Lỗi khi lưu file {FileName}", safeFileName);
            return ApiResponse<MessageDto>.Fail($"Không thể lưu file: {ex.Message}");
        }

        Message? replyMsg = null;
        if (replyToId.HasValue)
        {
            replyMsg = await _context.Messages
                .Include(m => m.Sender)
                .FirstOrDefaultAsync(m => m.Id == replyToId.Value && m.ConversationId == conversationId);
        }

        var sender = await _context.Users.FindAsync(senderId);
        var now = DateTimeOffset.UtcNow;
        var attachmentId = Guid.NewGuid();
        var fileUrl = $"/Chat/File/{attachmentId}";

        var message = new Message
        {
            Id = Guid.NewGuid(),
            ConversationId = conversationId,
            SenderId = senderId,
            Content = isImage ? $"[Ảnh] {safeFileName}" : $"[Tệp] {safeFileName}",
            MessageType = isImage ? "Image" : "File",
            ReplyToId = replyMsg?.Id,
            CreatedAt = now
        };

        _context.Messages.Add(message);

        var attachment = new MessageAttachment
        {
            Id = attachmentId,
            MessageId = message.Id,
            FileName = safeFileName,
            StorageKey = storageKey,
            FileType = safeContentType,
            FileSize = file.Length,
            CreatedAt = now
        };

        _context.MessageAttachments.Add(attachment);

        var conv = await _context.Conversations.FindAsync(conversationId);
        if (conv != null)
        {
            conv.LastMessageId = message.Id;
            conv.UpdatedAt = now;
        }

        try
        {
            await _context.SaveChangesAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Lưu thông tin file {FileName} vào DB thất bại, đang dọn tệp rác", safeFileName);
            await _storageService.DeleteFileAsync(storageKey);
            return ApiResponse<MessageDto>.Fail("Không thể lưu thông tin tệp đính kèm. Vui lòng thử lại.");
        }

        var replySenderName = replyMsg != null ? (replyMsg.Sender?.DisplayName ?? "Hệ thống") : null;
        var replyContent = replyMsg != null
            ? (replyMsg.IsRecalled ? "Tin nhắn đã được thu hồi" : (replyMsg.Content ?? ""))
            : null;

        var dto = new MessageDto
        {
            Id = message.Id,
            SenderId = senderId,
            SenderName = sender?.DisplayName ?? "Người dùng",
            SenderAvatar = sender?.AvatarUrl,
            Content = message.Content,
            MessageType = message.MessageType,
            CreatedAt = message.CreatedAt,
            FormattedTime = FormatVietnamTime(message.CreatedAt),
            IsSelf = true
        };

        var attachmentDto = MapAttachmentDto(attachment);

        await _hubContext.Clients.Groups(perm.MemberIds.Select(ChatHub.GetUserGroupName).ToList())
            .SendAsync("ReceiveMessage", new
            {
                id = message.Id,
                conversationId = conversationId,
                senderId = senderId,
                senderName = dto.SenderName,
                senderAvatar = dto.SenderAvatar ?? "",
                content = message.Content,
                messageType = message.MessageType,
                fileUrl = fileUrl,
                fileName = safeFileName,
                fileSize = file.Length,
                attachments = new[] { attachmentDto },
                replyToId = message.ReplyToId,
                replyToSenderName = replySenderName,
                replyToContent = replyContent,
                isPinned = false,
                createdAt = dto.FormattedTime
            });

        return ApiResponse<MessageDto>.Ok(dto, "Gửi file thành công.");
    }

    public async Task<ApiResponse> RecallMessageAsync(Guid messageId, Guid userId)
    {
        var message = await _context.Messages
            .Include(m => m.Attachments)
            .Include(m => m.Reactions)
            .FirstOrDefaultAsync(m => m.Id == messageId);
        if (message == null)
        {
            return ApiResponse.Fail("Không tìm thấy tin nhắn.");
        }

        if (message.SenderId != userId)
        {
            return ApiResponse.Fail("Bạn chỉ có thể thu hồi tin nhắn của chính mình.");
        }

        var isMember = await _context.ConversationMembers
            .AnyAsync(m => m.ConversationId == message.ConversationId && m.UserId == userId && m.LeftAt == null);
        if (!isMember)
        {
            return ApiResponse.Fail("Bạn không còn là thành viên của cuộc trò chuyện này.");
        }

        if (message.IsRecalled)
        {
            return ApiResponse.Fail("Tin nhắn này đã được thu hồi trước đó.");
        }

        var storageKeysToDelete = message.Attachments.Select(a => a.StorageKey).ToList();
        if (message.Attachments.Count > 0)
        {
            _context.MessageAttachments.RemoveRange(message.Attachments);
        }
        if (message.Reactions.Count > 0)
        {
            _context.MessageReactions.RemoveRange(message.Reactions);
        }

        message.IsRecalled = true;
        message.RecalledAt = DateTimeOffset.UtcNow;

        if (message.IsPinned)
        {
            message.IsPinned = false;
            message.PinnedAt = null;
            message.PinnedById = null;
        }

        await _context.SaveChangesAsync();

        foreach (var storageKey in storageKeysToDelete)
        {
            await _storageService.DeleteFileAsync(storageKey);
        }

        var conv = await _context.Conversations.AsNoTracking()
            .Where(c => c.Id == message.ConversationId)
            .Select(c => new { c.LastMessageId })
            .FirstOrDefaultAsync();

        await _hubContext.Clients.Groups(await GetActiveMemberUserGroupsAsync(message.ConversationId))
            .SendAsync("MessageRecalled", new
            {
                messageId = message.Id,
                conversationId = message.ConversationId,
                isLastMessage = conv?.LastMessageId == message.Id
            });

        return ApiResponse.Ok("Đã thu hồi tin nhắn.");
    }

    public async Task<ApiResponse<ChatMessageDetailDto>> TogglePinMessageAsync(Guid messageId, Guid userId)
    {
        var message = await _context.Messages
            .Include(m => m.Sender)
            .FirstOrDefaultAsync(m => m.Id == messageId);

        if (message == null)
        {
            return ApiResponse<ChatMessageDetailDto>.Fail("Không tìm thấy tin nhắn.");
        }

        var perm = await ValidateSendPermissionAsync(message.ConversationId, userId);
        if (!perm.Allowed)
        {
            return ApiResponse<ChatMessageDetailDto>.Fail(perm.Error ?? "Bạn không có quyền thao tác trong cuộc trò chuyện này.");
        }

        if (message.IsRecalled)
        {
            return ApiResponse<ChatMessageDetailDto>.Fail("Không thể ghim tin nhắn đã thu hồi.");
        }

        if (string.Equals(message.MessageType, "System", StringComparison.OrdinalIgnoreCase))
        {
            return ApiResponse<ChatMessageDetailDto>.Fail("Không thể ghim tin nhắn hệ thống.");
        }

        var now = DateTimeOffset.UtcNow;
        bool newPinState = !message.IsPinned;

        if (newPinState)
        {
            var oldPinned = await _context.Messages
                .Where(m => m.ConversationId == message.ConversationId && m.IsPinned && m.Id != message.Id)
                .ToListAsync();

            foreach (var old in oldPinned)
            {
                old.IsPinned = false;
                old.PinnedAt = null;
                old.PinnedById = null;
            }

            message.IsPinned = true;
            message.PinnedAt = now;
            message.PinnedById = userId;
        }
        else
        {
            message.IsPinned = false;
            message.PinnedAt = null;
            message.PinnedById = null;
        }

        await _context.SaveChangesAsync();

        var pinnedBy = await _context.Users.FindAsync(userId);
        var senderName = message.Sender?.DisplayName ?? "Hệ thống";
        var content = message.Content ?? "";

        await _hubContext.Clients.Groups(await GetActiveMemberUserGroupsAsync(message.ConversationId))
            .SendAsync("MessagePinned", new
            {
                conversationId = message.ConversationId,
                messageId = message.Id,
                isPinned = message.IsPinned,
                senderName = senderName,
                content = content,
                pinnedByName = pinnedBy?.DisplayName ?? "Người dùng"
            });

        var dto = new ChatMessageDetailDto
        {
            Id = message.Id,
            SenderId = message.SenderId ?? Guid.Empty,
            SenderName = senderName,
            SenderAvatar = message.Sender?.AvatarUrl,
            Content = content,
            MessageType = message.MessageType,
            CreatedAt = message.CreatedAt,
            FormattedTime = FormatVietnamTime(message.CreatedAt),
            IsSelf = message.SenderId == userId,
            IsPinned = message.IsPinned
        };

        return ApiResponse<ChatMessageDetailDto>.Ok(dto, message.IsPinned ? "Đã ghim tin nhắn." : "Đã bỏ ghim tin nhắn.");
    }

    public async Task<ApiResponse<List<AttachmentDto>>> GetAttachmentsAsync(Guid conversationId, Guid userId)
    {
        var isMember = await _context.ConversationMembers
            .AnyAsync(m => m.ConversationId == conversationId && m.UserId == userId && m.LeftAt == null);

        if (!isMember)
        {
            return ApiResponse<List<AttachmentDto>>.Fail("Không có quyền truy cập.");
        }

        var attachments = await _context.MessageAttachments
            .Where(a => a.Message.ConversationId == conversationId && !a.Message.IsRecalled)
            .OrderByDescending(a => a.CreatedAt)
            .Select(a => new AttachmentDto
            {
                Id = a.Id,
                FileName = a.FileName,
                FileType = a.FileType,
                FileSize = a.FileSize,
                FormattedSize = a.FileSize >= 1024 * 1024
                    ? $"{a.FileSize / (1024 * 1024)}mb"
                    : $"{a.FileSize / 1024}kb",
                StorageKey = a.StorageKey,
                IconClass = a.FileType.Contains("pdf") ? "bi-file-earmark-pdf text-danger" :
                            a.FileType.Contains("image") ? "bi-image text-success" :
                            a.FileType.Contains("word") ? "bi-file-earmark-word text-primary" : "bi-file-earmark-zip text-warning",
                BadgeColor = a.FileType.Contains("pdf") ? "danger" :
                             a.FileType.Contains("image") ? "success" :
                             a.FileType.Contains("word") ? "primary" : "warning"
            })
            .ToListAsync();

        return ApiResponse<List<AttachmentDto>>.Ok(attachments);
    }

    public async Task<ApiResponse<List<MessageReactionSummaryDto>>> ToggleReactionAsync(Guid messageId, Guid userId, string emoji)
    {
        var normalizedEmoji = (emoji ?? string.Empty).Trim();
        if (!AllowedReactionEmojis.Contains(normalizedEmoji))
        {
            return ApiResponse<List<MessageReactionSummaryDto>>.Fail("Biểu tượng cảm xúc không hợp lệ.");
        }

        var message = await _context.Messages
            .AsNoTracking()
            .FirstOrDefaultAsync(m => m.Id == messageId);
        if (message == null)
        {
            return ApiResponse<List<MessageReactionSummaryDto>>.Fail("Không tìm thấy tin nhắn.");
        }

        if (message.IsRecalled || string.Equals(message.MessageType, "System", StringComparison.OrdinalIgnoreCase))
        {
            return ApiResponse<List<MessageReactionSummaryDto>>.Fail("Không thể thả cảm xúc cho tin nhắn này.");
        }

        var perm = await ValidateSendPermissionAsync(message.ConversationId, userId);
        if (!perm.Allowed)
        {
            return ApiResponse<List<MessageReactionSummaryDto>>.Fail(perm.Error ?? "Không có quyền thao tác trong cuộc trò chuyện này.");
        }

        var existing = await _context.MessageReactions
            .FirstOrDefaultAsync(r => r.MessageId == messageId && r.UserId == userId && r.Emoji == normalizedEmoji);

        if (existing != null)
        {
            _context.MessageReactions.Remove(existing);
        }
        else
        {
            _context.MessageReactions.Add(new MessageReaction
            {
                Id = Guid.NewGuid(),
                MessageId = messageId,
                UserId = userId,
                Emoji = normalizedEmoji,
                CreatedAt = DateTimeOffset.UtcNow
            });
        }

        await _context.SaveChangesAsync();

        var updatedReactions = await _context.MessageReactions
            .AsNoTracking()
            .Include(r => r.User)
            .Where(r => r.MessageId == messageId)
            .ToListAsync();

        var summaries = BuildReactionSummaries(updatedReactions, userId);

        await _hubContext.Clients.Groups(perm.MemberIds.Select(ChatHub.GetUserGroupName).ToList())
            .SendAsync("MessageReactionUpdated", new
            {
                conversationId = message.ConversationId,
                messageId,
                reactions = summaries.Select(s => new
                {
                    emoji = s.Emoji,
                    count = s.Count,
                    userIds = s.UserIds,
                    userNames = s.UserNames
                })
            });

        return ApiResponse<List<MessageReactionSummaryDto>>.Ok(summaries);
    }

    public async Task<ApiResponse<List<MessageSearchHitDto>>> SearchMessagesAsync(Guid conversationId, Guid userId, string query, int limit = 30)
    {
        var isMember = await _context.ConversationMembers
            .AsNoTracking()
            .AnyAsync(m => m.ConversationId == conversationId && m.UserId == userId && m.LeftAt == null);
        if (!isMember)
        {
            return ApiResponse<List<MessageSearchHitDto>>.Fail("Bạn không phải thành viên của cuộc trò chuyện này.");
        }

        var normalizedQuery = NormalizeVietnamese(query);
        if (string.IsNullOrEmpty(normalizedQuery))
        {
            return ApiResponse<List<MessageSearchHitDto>>.Ok(new List<MessageSearchHitDto>());
        }

        int boundedLimit = Math.Clamp(limit, 1, 50);

        var candidates = await _context.Messages
            .AsNoTracking()
            .Where(m => m.ConversationId == conversationId
                     && !m.IsRecalled
                     && m.MessageType != "System"
                     && m.Content != null)
            .OrderByDescending(m => m.CreatedAt)
            .ThenByDescending(m => m.Id)
            .Take(2000)
            .Select(m => new
            {
                m.Id,
                Content = m.Content!,
                m.MessageType,
                m.CreatedAt,
                SenderName = m.Sender != null ? m.Sender.DisplayName : "Hệ thống",
                SenderAvatar = m.Sender != null ? m.Sender.AvatarUrl : null
            })
            .ToListAsync();

        var hits = candidates
            .Where(m => NormalizeVietnamese(m.Content).Contains(normalizedQuery, StringComparison.Ordinal))
            .Take(boundedLimit)
            .Select(m => new MessageSearchHitDto
            {
                MessageId = m.Id,
                SenderName = m.SenderName,
                SenderAvatar = m.SenderAvatar,
                Content = m.Content,
                MessageType = m.MessageType,
                FormattedTime = m.CreatedAt.ToOffset(VietnamOffset).ToString("dd/MM HH:mm")
            })
            .ToList();

        return ApiResponse<List<MessageSearchHitDto>>.Ok(hits);
    }
}


