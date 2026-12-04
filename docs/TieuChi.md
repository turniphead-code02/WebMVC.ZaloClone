# Theo dõi 18 tiêu chí chức năng

> Cặp 5 cập nhật. Lần đối chiếu gần nhất: **04/12/2026**, code `develop` tại `eb789d6`.
> Mỗi mục chưa đạt đã được chia nhỏ thành Issue (nhãn `feature`). Ai làm xong một mục thì sửa cột **Trạng thái** và ghi commit vào cột **Ghi chú**, rồi báo Cặp 5 kiểm tra lại.

**Ký hiệu:** ✅ Đạt đủ · ⚠️ Làm một phần · ❌ Chưa có

## Tổng quan

| Trạng thái | 28/11 | 04/12 |
|---|---|---|
| ✅ Đạt đủ | 8 | **14** |
| ⚠️ Làm một phần | 4 | **4** |
| ❌ Chưa có | 6 | **0** |

Issue còn mở: **#13** (Huy), **#14** (Sang), **#15** (Khôi).

## Bảng chi tiết

| # | Tiêu chí | Trạng thái | Phụ trách | Còn thiếu / Ghi chú |
|---|---|---|---|---|
| 1 | Thêm người dùng (đăng ký, gửi mail password) | ✅ | Huy, Tùng | Xong ở #10, #11. Đăng ký không còn ô mật khẩu, hệ thống sinh mật khẩu và gửi qua `IEmailSender`. **Lưu ý:** chưa cấu hình SMTP thì gửi mail thất bại và **đăng ký bị từ chối**. Muốn demo/test phải điền SMTP vào User Secrets |
| 2 | Password ≥ 8 ký tự, có chữ hoa, chữ thường, số, ký tự đặc biệt | ✅ | Huy, Tùng | Xong ở #7, #8. Dùng chung `PasswordPolicy` + `[StrongPassword]`, form đã đổi `minlength="8"` |
| 3 | Password gửi mail do hệ thống sinh ngẫu nhiên, đúng chính sách mục 2 | ✅ | Huy | Xong ở #9. Dùng `RandomNumberGenerator`, đủ 4 loại ký tự, có test kiểm tra |
| 4 | Đăng nhập (bắt đổi password ở lần đăng nhập đầu) | ⚠️ | Huy, Lead | **Issue: #13** (còn mở). Cột `must_change_password` đã có (#12). Đăng nhập xong có chuyển trang Đổi mật khẩu, nhưng `ForcePasswordChangeFilter` **chưa đăng ký** trong `Program.cs` nên gõ thẳng URL vẫn vào app được; câu báo lý do không hiện; đặt lại mật khẩu bằng OTP lách qua được |
| 5 | Liệt kê danh sách người dùng | ✅ | Đ.Long | Trang Admin có tìm kiếm, lọc, phân trang. Hỏi lại thầy xem có cần danh sách cho user thường không |
| 6 | Cập nhật profile (hình đại diện, password) | ✅ | Tùng, Huy | Đổi/xóa avatar (≤ 5 MB), đổi mật khẩu theo chính sách mới. Ngày sinh đang lưu ra file JSON, không vào DB |
| 7 | Hiển thị trạng thái online theo thời gian thực | ✅ | Khôi | `PresenceChanged` qua SignalR. Trạng thái lưu trong RAM nên chỉ đúng khi chạy 1 server |
| 8 | Hiển thị tin nhắn cá nhân, phân trang bằng thanh cuộn | ⚠️ | Khôi, Sang | **Issue: #14, #15** (còn mở). Cuộn lên đầu đã tải thêm tin cũ. Còn thiếu: API làm mất `isPinned`/trả lời trong JSON (#14); chưa có "Đang tải…", đổi hội thoại giữa lúc tải bị chèn nhầm tin, chưa có thanh cuộn thì không tải thêm được (#15) |
| 9 | Hiển thị trạng thái đã xem / chưa xem | ✅ | Khôi | Xong ở #16, #23. "Đã gửi" / "Đã xem" real-time dưới tin cuối; nhóm hiện "Đã xem (n)", bấm xem danh sách. Cần test tay trên 2 trình duyệt |
| 10 | Gửi file cá nhân | ✅ | Sang | Tải qua `/Chat/File/{id}` có kiểm tra thành viên. Lỗi ghép file theo tên đã sửa ở `8b2a475` |
| 11 | Tạo group (ít nhất 3 thành viên) | ✅ | Hải | Xong ở #17, #18. Server chặn dưới 3 người, chỉ tính bạn bè chưa bị chặn; form mờ nút tới khi chọn đủ |
| 12 | Hiển thị danh sách group mà thành viên tham gia | ✅ | Hải | Nằm chung danh sách hội thoại Cột 2; nhóm mới tạo tự hiện qua sự kiện `GroupCreated` |
| 13 | Hiển thị tin nhắn group, phân trang bằng thanh cuộn | ⚠️ | Khôi, Sang | **Issue: #14, #15** (còn mở). Giống mục 8 |
| 14 | Gửi file vào group | ✅ | Sang | Dùng chung luồng với mục 10 |
| 15 | Xóa thành viên group (chỉ owner) | ✅ | Hải | Server chặn nếu không phải trưởng nhóm. Lỗi nhỏ: người bị xóa không được báo real-time, vẫn nhận sự kiện ghim/thu hồi tới khi F5 |
| 16 | Thêm thành viên mới vào group (chỉ owner) | ✅ | Hải, Đ.Long | Xong ở #19, #24. Server kiểm tra trưởng nhóm, nút "Thêm" chỉ trưởng nhóm thấy. Lỗi nhỏ: người mới chưa nhận sự kiện ghim/thu hồi tới khi F5 |
| 17 | Giải tán group (chỉ owner) | ✅ | Hải, Đ.Long | Xong ở #20, #21, #22. Có API + nút + xác nhận; trưởng nhóm rời phải chuyển quyền. Lỗi nhỏ: trưởng nhóm mới phải F5 mới thấy nút Thêm/Giải tán |
| 18 | Ghim tin nhắn, hiển thị ở đầu cửa sổ chat | ⚠️ | Sang | Ghim real-time vẫn chạy, nhưng **API tải tin mới (#14) làm mất trường `isPinned`** nên banner ghim biến mất khi đồng bộ/tải lại tin. Sửa #14 là xong mục này |

## Việc còn lại

1. **#14** (Sang): đổi `MessagePageResultDto.Messages` thành `List<ChatMessageDetailDto>`, sửa 1 dòng là gỡ được cả mục 8, 13 và 18.
2. **#13** (Huy): đăng ký `ForcePasswordChangeFilter` trong `Program.cs` (nhờ Lead/Cặp 5 vì là file dùng chung), hiện câu báo lý do, chặn lách qua OTP.
3. **#15** (Khôi): thêm "Đang tải…", kiểm tra hội thoại sau khi tải xong, tự tải thêm khi chưa có thanh cuộn.

## Lỗi khác phát hiện thêm

| Issue | Lỗi | Phụ trách |
|---|---|---|
| #26 | API POST của nhóm chưa chống CSRF | Hải |
| #27 | API POST của chat chưa chống CSRF | Sang |
| #28 | Không đăng ký được khi chưa cấu hình SMTP | Tùng |
| #29 | Người bị xóa khỏi nhóm không được báo, vẫn nhận sự kiện | Hải |
| #30 | Thành viên mới không nhận ghim/thu hồi tới khi F5 | Hải |
| #31 | Trưởng nhóm mới phải F5 mới thấy nút | Đ.Long |
| #32 | Banner ghim mất khi tin ghim nằm ngoài các tin đã tải | Sang |
| #33 | `GetConversationData` mất `[HttpGet]` | Khôi |
| #34 | EF Core Tools 11.0.0 lệch EF Core 10.0.14 | Đ.Long |

## Kiểm tra tự động

Một số mục có test trong `tests/ZaloClone.Tests`, chạy tự động trên CI (hiện **18/18 pass**). Chạy thử trên máy (cần bật Docker Desktop):

```powershell
dotnet test ZaloClone.sln
```

Bảng test case chi tiết xem ở [`TestCases.md`](TestCases.md).
