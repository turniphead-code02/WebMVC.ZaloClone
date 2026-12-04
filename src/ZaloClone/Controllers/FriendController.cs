using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ZaloClone.Infrastructure;
using ZaloClone.Models.ViewModels.Friend;
using ZaloClone.Services.Friend;

namespace ZaloClone.Controllers;

[Authorize]
public class FriendController : Controller
{
    private readonly IFriendRequestService _friendRequestService;

    public FriendController(IFriendRequestService friendRequestService)
    {
        _friendRequestService = friendRequestService;
    }

    //Tìm kiếm + Gửi/Hủy lời mời

    // GET /Friend/Search
    [HttpGet]
    public async Task<IActionResult> SearchAsync()
    {
        var userId = User.GetUserId();
        ViewBag.PendingRequestCount = await _friendRequestService.CountIncomingPendingAsync(userId);
        var vm = new FriendSearchPageViewModel
        {
            SentRequests = await _friendRequestService.GetSentRequestsAsync(userId)
        };
        return View(vm);
    }

    // GET /Friend/FindUser?keyword=...   (AJAX)
    [HttpGet]
    public async Task<IActionResult> FindUserAsync(string? keyword)
    {
        var result = await _friendRequestService.SearchUserAsync(User.GetUserId(), keyword);
        return Json(result);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SendRequestAsync(Guid receiverId)
    {
        var result = await _friendRequestService.SendRequestAsync(User.GetUserId(), receiverId);
        return Json(result);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CancelRequestAsync(Guid requestId)
    {
        var result = await _friendRequestService.CancelRequestAsync(User.GetUserId(), requestId);
        return Json(result);
    }

    [HttpGet]
    public async Task<IActionResult> ListAsync()
    {
        var userId = User.GetUserId();
        ViewBag.PendingRequestCount = await _friendRequestService.CountIncomingPendingAsync(userId);
        ViewBag.BlockedUsers = await _friendRequestService.GetBlockedUsersAsync(userId);
        var friends = await _friendRequestService.GetFriendsAsync(userId);
        return View("List", friends);
    }

    // Xem các lời mời kết bạn đang chờ duyệt
    // GET /Friend/Requests
    [HttpGet]
    public async Task<IActionResult> RequestsAsync()
    {
        var requests = await _friendRequestService.GetIncomingRequestsAsync(User.GetUserId());
        ViewBag.PendingRequestCount = requests.Count;
        return View("Requests", requests);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> AcceptRequestAsync(Guid requestId)
    {
        var result = await _friendRequestService.AcceptRequestAsync(User.GetUserId(), requestId);
        return Json(result);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RejectRequestAsync(Guid requestId)
    {
        var result = await _friendRequestService.RejectRequestAsync(User.GetUserId(), requestId);
        return Json(result);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> BlockAsync(Guid friendId)
    {
        var result = await _friendRequestService.BlockAsync(User.GetUserId(), friendId);
        return Json(result);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> UnblockAsync(Guid targetUserId)
    {
        var result = await _friendRequestService.UnblockAsync(User.GetUserId(), targetUserId);
        return Json(result);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> UnfriendAsync(Guid friendId)
    {
        var result = await _friendRequestService.UnfriendAsync(User.GetUserId(), friendId);
        return Json(result);
    }

    //GIAI ĐOẠN 2

    // Task 1: bấm "Nhắn tin" -> tìm/tạo chat 1-1 rồi trả đường dẫn khung chat
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> StartChat(Guid friendId)
    {
        var result = await _friendRequestService.GetOrCreateDirectConversationAsync(User.GetUserId(), friendId);
        if (result.Success && result.Data != null)
        {
            result.Data.Url = Url.Action("Index", "Home", new { conversationId = result.Data.ConversationId }) ?? "/";
        }
        return Json(result);
    }

    // Task 2: số lời mời đến đang chờ, hiện trên badge icon Bạn bè
    [HttpGet]
    public async Task<IActionResult> PendingCount()
    {
        var count = await _friendRequestService.CountIncomingPendingAsync(User.GetUserId());
        return Json(ApiResponse<int>.Ok(count));
    }
}

