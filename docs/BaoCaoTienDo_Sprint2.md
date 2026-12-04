# Báo cáo tiến độ Sprint 2 — Zalo Clone (ASP.NET Core MVC)

> Cặp 5 tổng hợp ngày **04/12/2026**, code nhánh `develop`.
> Số liệu lấy từ lịch sử commit, GitHub Issues và GitHub Actions của repo `turniphead-code02/WebMVC.ZaloClone`.

## 1. Tóm tắt

| Hạng mục | Kết quả |
|---|---|
| 18 tiêu chí chức năng của đề | **18/18 đạt** trên code (chi tiết: [`TieuChi.md`](TieuChi.md)) |
| GitHub Issues | **43** Issue, đã đóng **41**, còn mở **2** (#43, #44) |
| Test tự động (`tests/ZaloClone.Tests`) | **58/58 pass**, chạy tự động trên CI mỗi lần push |
| Test case viết tay ([`TestCases.md`](TestCases.md)) | 9 module, phần lớn case đã đối chiếu với test tự động |
| CI (GitHub Actions `Build`) | Xanh. Đã sửa lỗi workflow khiến mọi lần push trước 23/11 đều fail |

## 2. Tiến độ theo bảng phân công Sprint 2

| Cặp | Thành viên | Task được giao | Trạng thái | Minh chứng |
|---|---|---|---|---|
| 1 | Lê Thanh Tùng | Đồng bộ avatar thật trên 4 cột | ✅ Xong | PR #25 (`ef63864`), #8, #11 |
| 1 | Đặng Huy | Thông báo lỗi/thành công; SecurityStamp; chính sách mật khẩu, OTP | ✅ Xong | `fc988a4` (#3), `4bc5c6c` (#7, #9, #10) |
| 2 | Lê Tấn Tài | Nút "Nhắn tin"; thông báo real-time lời mời kết bạn | ✅ Xong | `deb91fa` |
| 2 | Phạm Văn Hào | Chặn / Bỏ chặn người dùng | ⚠️ Chặn xong, **chưa có Bỏ chặn** | `a2c9a44`, `f4c0abb`; còn #43 |
| 3 | Ngô Đăng Khôi | Online thật, đang soạn tin, tin chưa đọc, đã xem | ✅ Xong | `4f727ed` (#16, #23) |
| 3 | Nguyễn Sang | Thu hồi, trả lời, ghim tin nhắn; phân trang tin | ✅ Xong | `3f472b9` (#5), `8b2a475` (#14) |
| 4 | Hải | UI quản lý nhóm ở Cột 4: thêm/xóa/rời/giải tán | ✅ Xong | `beef063` (#17–#21) |
| 4 | Trần Đức Long | Xóa mềm / khôi phục tài khoản, danh sách nhóm trong Admin | ✅ Xong | `07af431`, `cc17b81` (#22, #24) |
| Lead | turniphead-code02 | Bảo mật, migration, triển khai production | ✅ Xong | `69e38ef` (#2, #4, #6), #12 |
| 5 | Q.Long | Test case E2E, ghi bug lên Issues | ✅ Xong | Xem mục 3 |
| 5 | P.Long | Test case E2E, báo cáo | ⚠️ **Chưa có commit** | Đang được giao #43, #44 |

Số commit (không tính merge) từ 15/11: Q.Long 42 · Lead 8 · Huy 5 · Hải 5 · Tùng 3 · Sang 3 · Hào 1 · Tài 1 · Đ.Long 1 · Khôi 1 · P.Long 0.

## 3. Công việc kiểm thử và sửa lỗi của Cặp 5

- **Hạ tầng:** sửa workflow CI (`hashFiles` ở cấp job làm mọi lần build fail), xóa `UserSecretsId` trùng, ghim EF Core Tools đúng phiên bản.
- **Test case viết tay:** 9 module, gồm Tài khoản, Profile, Chat 1-1, Hạ tầng, Bạn bè, Chặn, Nhóm, Admin và luồng E2E.
- **Test tự động:** dựng project xUnit + Testcontainers (PostgreSQL 16 thật), hiện có 58 test cho cả 4 cặp.
- **Ghi bug và theo dõi:** mở 43 Issue, theo dõi trạng thái trong [`TieuChi.md`](TieuChi.md).
- **Sửa lỗi:** sửa trực tiếp các Issue còn tồn đọng trước buổi chốt: #13, #14, #15, #26–#34, #36–#38.

## 4. Lỗi nghiêm trọng đã phát hiện và xử lý

| Issue | Lỗi | Mức độ | Cách phát hiện |
|---|---|---|---|
| #2 | QuickLogin vào được mọi tài khoản, kể cả Admin, không cần mật khẩu | Rất nặng | Đọc code + test tự động |
| #4 | Người ngoài đọc được tin nhắn của hội thoại khác | Rất nặng | Đọc code + test tự động |
| #26, #27 | Các API POST của nhóm và chat chưa chống CSRF | Nặng | Đọc code |
| #13 | Bắt đổi mật khẩu lần đầu không có tác dụng (bộ lọc chưa đăng ký) | Nặng | Đọc code + test |
| #36, #37 | Tạo / thêm / xóa / rời / giải tán nhóm đều lỗi 500 trên DB thật | Nặng | Test tự động với PostgreSQL thật |
| #38 | Xóa mềm tài khoản trong Admin lỗi 500 | Nặng | Test tự động |
| #5, #6, #14, #32 | Tin thu hồi hiện lại, chỉ tải tin cũ nhất, mất trạng thái ghim | Trung bình | Test tự động |

Tất cả các lỗi trên đã được sửa và có test tự động để tránh lỗi quay lại.

## 5. Việc còn lại

1. **#43 — Bỏ chặn người dùng** (P.Long): thêm API và nút Bỏ chặn.
2. **#44 — Đăng xuất ngay khi bị Admin khóa** (P.Long): `chat.js` xử lý sự kiện `ForceLogout`; mở khóa không gửi sự kiện này.
3. **Test tay trên 2 trình duyệt** các phần real-time: đã xem, xóa thành viên, thêm thành viên, đổi trưởng nhóm, luồng E2E-01 (danh sách bước ở cuối [`TieuChi.md`](TieuChi.md)).
4. **Cấu hình SMTP** cho bản demo để đăng ký gửi được mật khẩu qua email.
5. **Hoàn thiện báo cáo đồ án** cuối kỳ.

## 6. Ghi chú

- Ngày sinh người dùng đang lưu ra file JSON, chưa lưu vào DB.
- Trạng thái online lưu trong RAM, chỉ chính xác khi chạy một máy chủ.
