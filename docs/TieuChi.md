# Theo dõi 18 tiêu chí chức năng

> Cặp 5 cập nhật. Lần đối chiếu gần nhất: **04/12/2026**, code `develop` tại `ac4a5da`.
> Ai sửa gì liên quan tới một mục thì ghi commit vào cột **Ghi chú** và báo Cặp 5 kiểm tra lại.

**Ký hiệu:** ✅ Đạt đủ · ⚠️ Làm một phần · ❌ Chưa có

## Tổng quan

| Trạng thái | 28/11 | 04/12 (sáng) | 04/12 (sau sửa) |
|---|---|---|---|
| ✅ Đạt đủ | 8 | 14 | **18** |
| ⚠️ Làm một phần | 4 | 4 | **0** |
| ❌ Chưa có | 6 | 0 | **0** |

**Không còn Issue nào mở.** Cả 18 mục đã đạt trên code và qua test tự động (**32/32 pass**). Việc còn lại là **test tay trên 2 trình duyệt** các phần real-time (xem cuối trang).

## Bảng chi tiết

| # | Tiêu chí | Trạng thái | Phụ trách | Ghi chú |
|---|---|---|---|---|
| 1 | Thêm người dùng (đăng ký, gửi mail password) | ✅ | Huy, Tùng | #10, #11, #28. Đăng ký không có ô mật khẩu; hệ thống sinh mật khẩu và gửi mail. Máy dev chưa có SMTP thì hiện mật khẩu tạm thời trên màn hình (`0a7fc7b`). Demo thật cần điền SMTP vào User Secrets |
| 2 | Password ≥ 8 ký tự, có chữ hoa, chữ thường, số, ký tự đặc biệt | ✅ | Huy, Tùng | #7, #8. Dùng chung `PasswordPolicy` + `[StrongPassword]`, form `minlength="8"` |
| 3 | Password gửi mail do hệ thống sinh ngẫu nhiên, đúng chính sách mục 2 | ✅ | Huy | #9. `RandomNumberGenerator`, đủ 4 loại ký tự, có test |
| 4 | Đăng nhập (bắt đổi password ở lần đăng nhập đầu) | ✅ | Huy, Lead | #12, #13. Cột `must_change_password`; `ForcePasswordChangeFilter` chặn mọi trang tới khi đổi mật khẩu, hiện câu báo lý do, không lách được qua OTP (`0152dbc`). Test ACC-25, ACC-26 |
| 5 | Liệt kê danh sách người dùng | ✅ | Đ.Long | Trang Admin có tìm kiếm, lọc, phân trang. Hỏi lại thầy xem có cần danh sách cho user thường không |
| 6 | Cập nhật profile (hình đại diện, password) | ✅ | Tùng, Huy | Đổi/xóa avatar (≤ 5 MB), đổi mật khẩu theo chính sách mới. Ngày sinh đang lưu ra file JSON, không vào DB |
| 7 | Hiển thị trạng thái online theo thời gian thực | ✅ | Khôi | `PresenceChanged` qua SignalR. Trạng thái lưu trong RAM nên chỉ đúng khi chạy 1 server |
| 8 | Hiển thị tin nhắn cá nhân, phân trang bằng thanh cuộn | ✅ | Khôi, Sang | #14, #15. Cuộn lên đầu tải thêm 30 tin, giữ vị trí đang xem, có "Đang tải…", không chèn nhầm khi đổi hội thoại (`a30732b`, `3724887`). Đã chạy thử: 30 → 42 tin. Test CHAT-25, CHAT-26 |
| 9 | Hiển thị trạng thái đã xem / chưa xem | ✅ | Khôi | #16, #23. "Đã gửi" / "Đã xem" real-time dưới tin cuối; nhóm hiện "Đã xem (n)" |
| 10 | Gửi file cá nhân | ✅ | Sang | Tải qua `/Chat/File/{id}` có kiểm tra thành viên; upload có chống CSRF (#27) |
| 11 | Tạo group (ít nhất 3 thành viên) | ✅ | Hải | #17, #18. Server chặn dưới 3 người, chỉ tính bạn bè chưa bị chặn; form mờ nút tới khi chọn đủ |
| 12 | Hiển thị danh sách group mà thành viên tham gia | ✅ | Hải | Nằm chung danh sách hội thoại Cột 2; nhóm mới tự hiện qua `GroupCreated`, bị xóa thì tự biến mất qua `MemberRemoved` |
| 13 | Hiển thị tin nhắn group, phân trang bằng thanh cuộn | ✅ | Khôi, Sang | Giống mục 8 |
| 14 | Gửi file vào group | ✅ | Sang | Dùng chung luồng với mục 10 |
| 15 | Xóa thành viên group (chỉ owner) | ✅ | Hải | Server chặn nếu không phải trưởng nhóm; người bị xóa được báo real-time và không nhận sự kiện của nhóm nữa (#29, `b91a402`) |
| 16 | Thêm thành viên mới vào group (chỉ owner) | ✅ | Hải, Đ.Long | #19, #24. Chỉ trưởng nhóm thêm được; người mới nhận ngay ghim/thu hồi (#30, `6fedfd1`) |
| 17 | Giải tán group (chỉ owner) | ✅ | Hải, Đ.Long | #20, #21, #22. Có API + nút + xác nhận; trưởng nhóm rời phải chuyển quyền, trưởng nhóm mới thấy nút ngay (#31, `bd3ea83`) |
| 18 | Ghim tin nhắn, hiển thị ở đầu cửa sổ chat | ✅ | Sang | Banner ghim giữ được kể cả khi tin ghim cũ hơn trang đã tải; bấm banner tự cuộn tới tin (#32, `b803f0c`). Test CHAT-27 |

## Bảo mật đã bổ sung

- Mọi POST của nhóm và chat bắt buộc antiforgery token (#26, #27). `chat.js` tự gửi header `RequestVerificationToken`.
- Sự kiện ghim/thu hồi/rời nhóm gửi theo **thành viên hiện tại** (`user:{id}`), không theo nhóm `conv:{id}` cũ.

## Cần test tay trên 2 trình duyệt (Thứ 7)

Phần này test tự động chưa phủ được:

1. A gửi tin, B mở hội thoại → phía A đổi "Đã gửi" thành "Đã xem" không cần F5 (mục 9).
2. Trưởng nhóm xóa B → B thấy thông báo, nhóm biến khỏi Cột 2 của B (mục 15).
3. Trưởng nhóm thêm C (C không F5) → ghim/thu hồi tin, C thấy ngay (mục 16).
4. Trưởng nhóm rời nhóm, chọn B → B thấy nút Thêm / Giải tán ngay (mục 17).
5. Đăng ký tài khoản mới → đăng nhập bằng mật khẩu tạm → bị bắt đổi mật khẩu, gõ thẳng `/` cũng bị đẩy về (mục 1, 4).

## Issue đã đóng

- Chức năng: #7–#24 (18 Issue).
- Bug: #2–#6, #26–#34.

## Kiểm tra tự động

Test trong `tests/ZaloClone.Tests` chạy tự động trên CI (hiện **32/32 pass**). Chạy thử trên máy (cần bật Docker Desktop):

```powershell
dotnet test ZaloClone.sln
```

Bảng test case chi tiết xem ở [`TestCases.md`](TestCases.md).
