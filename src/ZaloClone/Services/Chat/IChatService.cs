using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using ZaloClone.Infrastructure;
using ZaloClone.Models.ViewModels.Chat;

namespace ZaloClone.Services.Chat;

public class ChatMessageDetailDto : MessageDto
{
    public Guid? ReplyToId { get; set; }
    public string? ReplyToSenderName { get; set; }
    public string? ReplyToContent { get; set; }
    public bool IsPinned { get; set; }
    public List<MessageReactionSummaryDto> Reactions { get; set; } = new();
}

public class MessageReactionSummaryDto
{
    public string Emoji { get; set; } = string.Empty;
    public int Count { get; set; }
    public bool ReactedByMe { get; set; }
    public List<Guid> UserIds { get; set; } = new();
    public List<string> UserNames { get; set; } = new();
}

public class MessageSearchHitDto
{
    public Guid MessageId { get; set; }
    public string SenderName { get; set; } = string.Empty;
    public string? SenderAvatar { get; set; }
    public string Content { get; set; } = string.Empty;
    public string MessageType { get; set; } = "Text";
    public string FormattedTime { get; set; } = string.Empty;
}

/// <summary>
/// Một trang tin nhắn. Khai báo đúng kiểu ChatMessageDetailDto để System.Text.Json
/// không bỏ mất isPinned / replyTo* khi trả JSON (issue #14).
/// </summary>
public class MessagePageResultDto
{
    public List<ChatMessageDetailDto> Messages { get; set; } = new();
    public bool HasMore { get; set; }

    /// <summary>Tin đang ghim của hội thoại (kể cả khi nằm ngoài trang đã tải). Chỉ trả ở trang đầu (before = null).</summary>
    public PinnedMessageDto? PinnedMessage { get; set; }
}

public class PinnedMessageDto
{
    public Guid MessageId { get; set; }
    public string SenderName { get; set; } = string.Empty;
    public string Content { get; set; } = string.Empty;
}

public interface IChatService
{
    Task<ApiResponse<List<MessageDto>>> GetMessagesAsync(Guid conversationId, Guid userId, int skip = 0, int take = 50);
    Task<ApiResponse<MessagePageResultDto>> GetMessagesWithMetaAsync(Guid conversationId, Guid userId, Guid? before = null, int take = 30);
    Task<ApiResponse<MessageDto>> SendTextMessageAsync(Guid conversationId, Guid senderId, string content, Guid? replyToId = null);
    Task<ApiResponse<MessageDto>> SendFileAttachmentAsync(Guid conversationId, Guid senderId, IFormFile file, Guid? replyToId = null);
    Task<ApiResponse> RecallMessageAsync(Guid messageId, Guid userId);
    Task<ApiResponse<ChatMessageDetailDto>> TogglePinMessageAsync(Guid messageId, Guid userId);
    Task<ApiResponse<List<AttachmentDto>>> GetAttachmentsAsync(Guid conversationId, Guid userId);
    Task<ApiResponse<List<MessageReactionSummaryDto>>> ToggleReactionAsync(Guid messageId, Guid userId, string emoji);
    Task<ApiResponse<List<MessageSearchHitDto>>> SearchMessagesAsync(Guid conversationId, Guid userId, string query, int limit = 30);
}
