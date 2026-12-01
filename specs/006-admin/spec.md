# Feature Specification: Trang quản trị

**Branch**: `feat/admin` | **Created**: 2026-11-30 | **Status**: Đã chốt quyết định 1–7 và C1–C12; Đ1–Đ4 đã duyệt

## Bối cảnh

Hiện muốn xem số liệu, khóa tài khoản phá rối, xóa phòng hoặc sửa số dư đều phải sửa DB bằng tay, dễ làm vỡ bất biến XP/Xu và không để lại dấu vết. Trang quản trị làm các việc này qua API có kiểm quyền và có nhật ký ghi cùng transaction.

## Quyết định đã chốt *(không tự thay đổi)*

1. **Quyền admin**: cột `Users."Role"` (`user`/`admin`). Chỉ cấp/thu bằng SQL tay, web không có API cấp quyền. Role đọc từ DB mỗi request, không tin claim.
2. **Khóa tài khoản có hiệu lực ngay**: `LockedAt` + `TokenVersion`, kiểm ở `OnTokenValidated` bằng một truy vấn theo khóa chính, không cache. Không khóa chính mình; khóa được admin khác.
3. **Phạm vi bản đầu**: (a) thống kê chỉ đọc; (b) danh sách/tìm user, khóa/mở khóa; (c) xóa phòng khác `InProgress`; (d) chỉnh Xu/XP kèm ghi chú.
4. **Nhật ký** `AdminActions`, ghi cùng transaction với thao tác; có API chỉ đọc.
5. **API** `/api/admin/*`: ẩn danh 401, user thường 403, rate limit riêng, lỗi 400/409 có `code`.
6. **Frontend** `/admin`, link chỉ hiện với admin, xác nhận trước mỗi thao tác ghi.
7. **Production**: một migration, SQL idempotent từ `20261121094752_AddPracticeMode`, RLS cho bảng mới, câu SQL cấp admin đầu tiên.

### Các điểm đã chốt ở vòng duyệt (C1–C12, dùng trong `plan.md` và `tasks.md`)

| # | Chốt |
|---|---|
| C1 | Chủ phòng: kiểm tài khoản từ DB khi vào phòng với vai trò chủ phòng và ở **mỗi** method host. Không dùng registry để ngắt kết nối |
| C2 | Người chơi có tài khoản bị khóa: chặn `JoinRoom` và `SubmitAnswer` theo `LockedAt`. Điểm đã có vẫn được tính thưởng |
| C3 | Thêm `GET /api/admin/rooms/{code}` tra đúng mã; không có danh sách phòng |
| C4 | JWT thiếu claim version được coi là **version 0**, không bắt đăng nhập lại khi deploy |
| C5 | Thêm `Microsoft.AspNetCore.SignalR.Client` 8.0.x **chỉ** vào `QuizBattle.Tests`. Test hub bằng kết nối thật qua TestServer: từ chối kết nối khi bị khóa hoặc lệch version; chặn method host khi bị khóa giữa chừng |
| C6 | FK `AdminActions.AdminUserId`: `RESTRICT` |
| C7 | `CoinTransactions.AdminActionId`: nullable, unique, FK `RESTRICT`; có giá trị khi và chỉ khi là `AdminAdjustment` |
| C8 | Khóa người đã khóa / mở người chưa khóa: 409 `already_locked` / `not_locked`; không ghi nhật ký, không tăng version |
| C9 | `AdminActions."RequestId"` uuid `NOT NULL UNIQUE`. Frontend sinh **một** RequestId mỗi lần mở hộp thoại. Trùng: 409 `duplicate_request`, không phát lại kết quả, không đổi dữ liệu |
| C10 | Rate limit 60 request/phút mỗi admin, code `ADMIN_RATE_LIMIT` |
| C11 | `role` nằm trong `UserDto` (đăng nhập, đăng ký, `/api/auth/me`), chỉ để ẩn/hiện giao diện |
| C12 | Bật RLS ngay trong migration |

**Chốt thêm ở vòng duyệt**
- Quyền admin là **authorization policy** đọc role từ `HttpContext.Items`; không kiểm role trong controller hay service. Policy là cổng chính; bước kiểm lại trong transaction (Đ1) chỉ chống chạy đua, không thay policy. User thường gọi 61 lần/phút phải nhận đủ 61 lần 403, không có 429.
- "Live" trong yêu cầu là `RoomStatus.InProgress`; mã lỗi vẫn là `room_live`.
- Thao tác lên user khóa **cả** dòng admin và dòng user đích bằng một câu `ORDER BY "Id" FOR UPDATE`.
- `DROP` duy nhất được phép trong SQL production: `DROP CONSTRAINT "CK_CoinTransactions_ReasonShape"`, `ADD` lại ngay sau đó trong cùng transaction.

## Chỗ code khác với yêu cầu

| # | Code hiện tại | Cách xử lý trong spec |
|---|---|---|
| K1 | Không có `Live`; enum là `Draft, Lobby, InProgress, Finished` (`RoomStatus.cs`) | `Live` = `InProgress` |
| K2 | Chủ phòng chỉ xóa được `Draft`/`Finished` (`RoomRepository.DeleteDeletableAsync`) | Giữ nguyên; admin có luồng riêng, xóa được cả `Lobby` |
| K3 | Chưa có exception nào được map sang 403 (`GlobalExceptionHandler`) | Thêm `ForbiddenException` có `Code` |
| K4 | Khách luôn có `Player.UserId = null`; người chơi có tài khoản vào hub bằng token phiên, không bằng JWT | Chặn theo `LockedAt` của `Player.UserId` (C2) |
| K5 | `GameHub` cho kết nối ẩn danh; JWT hỏng vẫn kết nối được, đến `JoinRoom` mới báo lỗi | Gắn policy vào endpoint hub (Đ2) |
| K6 | `GetOptionalUserId()` dựa vào `OnAuthenticationFailed`, dự kiến không chạy khi `OnTokenValidated` gọi `Fail()` | Hàm vẫn rơi về `token_invalid`, JoinPage đã xử lý; khóa hành vi bằng test |
| K7 | PlayPage chuyển về `/join` không kèm lý do khi `JoinRoom/not_found`; RoomLivePage vẫn hiện phòng chờ | Đã sửa hai trang ở đợt 9 |
| K8 | `User.TotalXp` ghi "chỉ tăng"; `CLAUDE.md:60`, `PracticeAnswer.cs`, `XpInvariant.cs` ghi bất biến hai nguồn | Sửa cả bốn chỗ cùng đợt với migration |

## User Scenarios & Testing

### User Story 1 — Chỉ admin vào được trang quản trị (P1)
**Kiểm thử**: mọi endpoint: ẩn danh 401, user thường 403, admin 200/204. Giữ nguyên một token: cấp quyền bằng SQL → 200 ngay; thu quyền bằng SQL → 403 ngay. User thường gọi 61 lần trong một phút → 61 lần 403.

### User Story 2 — Khóa tài khoản có hiệu lực ngay (P1)
**Kiểm thử**:
- Sau khi khóa, token cũ bị 401 ở request kế tiếp. Mở khóa rồi, token cũ vẫn bị 401; đăng nhập lại thì dùng được.
- Đúng mật khẩu nhưng bị khóa → 403 `ACCOUNT_LOCKED`; sai mật khẩu → 401 như cũ, không lộ trạng thái khóa.
- Token không có claim version: bị khóa → 401; khóa rồi mở → 401; chưa từng bị khóa → 200.
- Chủ phòng đang ở hub bị khóa → method host kế tiếp bị từ chối. Kết nối mới bằng token cũ bị từ chối (401).
- Người chơi có tài khoản bị khóa không nộp được đáp án và không vào lại được; khách cùng phòng không bị ảnh hưởng.

### User Story 3 — Chỉnh Xu/XP an toàn (P1)
**Kiểm thử**: hai request đồng thời không làm âm số dư, không mất cập nhật; bất biến Xu và XP đúng sau mọi thao tác; kết quả âm → 409, không cắt về 0; tự chỉnh mình → 409. Cùng một RequestId gửi đồng thời → một thành công, một `duplicate_request`, dữ liệu đổi đúng một lần.

### User Story 4 — Xóa phòng không làm mất XP/Xu (P2)
**Kiểm thử**: xóa phòng `Finished` có thưởng trận và lượt ôn tập → bất biến vẫn đúng, các dòng thưởng còn và `RoomId` là null. `InProgress` → 409 `room_live`. Người trong phòng `Lobby` nhận thông báo và rời màn chờ.

### User Story 5 — Nhật ký tin cậy (P1)
**Kiểm thử**: thao tác thành công có đúng một dòng; thao tác lỗi (kể cả lỗi sau khi ghi, trước khi commit) không có dòng nào. Xóa phòng xong nhật ký vẫn còn mã phòng.

### User Story 6 — Xem thống kê (P2)
**Kiểm thử**: số liệu đúng ở hai bên mốc nửa đêm VN; đủ 4 trạng thái phòng, kể cả trạng thái có 0 phòng.

### Edge Cases
- Hai admin khóa lẫn nhau cùng lúc: đúng một bên 204, bên kia 403 `admin_revoked`, không deadlock.
- Admin bị thu quyền, bị khóa hoặc đổi version trong lúc request đang chờ khóa dòng: 403 `admin_revoked`, không đổi dữ liệu, không có nhật ký.
- Admin thao tác đúng lúc trận có cả admin và user đích kết thúc: không deadlock.
- Admin xóa phòng đúng lúc có người nộp ôn tập trên phòng đó (kể cả chủ phòng tự ôn), hoặc lúc phòng khác có chung người chơi đang chốt thưởng: không deadlock, không 500, bất biến XP/Xu đúng.
- Phòng chuyển sang `InProgress` trong lúc lệnh xóa đang chờ khóa: lệnh xóa phải thấy trạng thái mới và trả 409.
- Gửi lại lệnh khóa hoặc xóa phòng đã thành công với cùng RequestId: `duplicate_request`, không phải `already_locked` hay 404.
- Hai admin gửi trùng RequestId cho hai user khác nhau: đúng một request thành công; request kia 409, không phải 500.
- DB lỗi khi kiểm tài khoản: 500, không phải 401, để frontend không xóa phiên.
- Client hủy request đúng lúc đang kiểm tài khoản: request bị từ chối, không có log Error. Lỗi DB và lỗi hủy do nguyên nhân khác vẫn là 500 và vẫn được ghi log.
- Tài khoản không còn trong DB: 401.
- Từ khóa tìm kiếm có `%`, `_` hoặc `\` được coi là ký tự thường.

## Requirements

### Functional Requirements

**Quyền và phiên**
- **FR-001**: `Users."Role"` chỉ nhận `user` hoặc `admin`, mặc định `user`. Không API nào thay đổi cột này.
- **FR-002**: Mỗi request có JWT hợp lệ chạy đúng một truy vấn theo khóa chính lấy `LockedAt`, `TokenVersion`, `Role`; không cache. Không có user, bị khóa hoặc lệch version → xác thực thất bại.
- **FR-003**: JWT phát hành mới có claim version. Thiếu claim = 0; claim có nhưng không phải số nguyên = từ chối.
- **FR-004**: Policy admin đọc role từ `HttpContext.Items`. Role không nằm trong JWT và không được kiểm trong controller/service.
- **FR-005**: Đăng nhập đúng mật khẩu vào tài khoản bị khóa → 403 `ACCOUNT_LOCKED`.
- **FR-006**: Khóa: `LockedAt = now`, `TokenVersion + 1`. Mở khóa: `LockedAt = NULL`, giữ nguyên version.

**Real-time**
- **FR-007**: Endpoint hub từ chối kết nối (401) khi JWT đúng chữ ký, còn hạn nhưng tài khoản bị khóa, lệch version hoặc không tồn tại. Kết nối ẩn danh và JWT hết hạn giữ hành vi hiện tại.
- **FR-008**: `JoinRoom` (vai trò chủ phòng), `StartGame`, `EndQuestion`, `NextQuestion` kiểm lại tài khoản từ DB. Không đạt → gửi `Error` code `unauthorized`, **rồi** ném `HubException` nội dung cố định `ACCOUNT_REJECTED`; trạng thái phòng không đổi.
- **FR-009**: `JoinRoom` (người chơi) và `SubmitAnswer` bị từ chối theo cùng cách với FR-008 (`Error/unauthorized` rồi `HubException: ACCOUNT_REJECTED`) khi `Player.UserId` đang bị khóa. Khách không tốn thêm truy vấn.
- **FR-010**: Xóa phòng `Lobby` xong thì gửi `Error { method: "JoinRoom", code: "not_found" }` tới group của phòng. Không thêm sự kiện mới.

**Thao tác ghi**
- **FR-011**: Mọi thao tác ghi bắt buộc có `requestId` khác rỗng. Trùng → 409 `duplicate_request`, được ưu tiên hơn lỗi 404 và lỗi trạng thái, nhưng đứng sau `admin_revoked`. Yêu cầu thất bại không chiếm RequestId.
- **FR-012**: Khóa, chỉnh Xu hoặc chỉnh XP của chính mình → 409 `cannot_target_self`.
- **FR-013**: Xóa phòng khóa dòng `Rooms` trước rồi mới kiểm trạng thái. `InProgress` → 409 `room_live`. Trước khi xóa phải khóa mọi tài khoản liên quan (admin, người có thưởng, người có lượt ôn của phòng) bằng một câu theo `Id`; danh sách đọc sau khi đã khóa phòng.
- **FR-014**: Chỉnh Xu/XP: `delta` nguyên, khác 0, `|delta| ≤ 10000`; ghi chú 3–200 ký tự sau khi cắt khoảng trắng hai đầu và không chứa ký tự NUL (Postgres không lưu được).
- **FR-015**: Chỉnh Xu tạo một `CoinTransactions` với `Reason = AdminAdjustment`. Kết quả âm → 409 `insufficient_balance`.
- **FR-016**: Chỉnh XP tạo một `XpAdjustments`. Kết quả âm → 409 `insufficient_xp`.
- **FR-017**: Bất biến: `TotalXp = SUM(MatchRewards.Xp) + SUM(PracticeAnswers.XpAwarded) + SUM(XpAdjustments.Delta)`; `CoinBalance = SUM(CoinTransactions.Amount)`.
- **FR-018**: Mỗi thao tác ghi thành công tạo đúng một `AdminActions` trong cùng transaction. Không có API sửa hoặc xóa nhật ký.
- **FR-024**: Trong mọi transaction ghi, sau khi lấy khóa phải kiểm lại dòng admin: `Role = admin`, `LockedAt IS NULL`, `TokenVersion` bằng version của token. Không đạt → 403 `admin_revoked`, rollback, không ghi nhật ký. Thao tác lên user đọc dòng admin từ câu `FOR UPDATE`; xóa phòng đọc dòng admin từ câu `FOR SHARE` khóa mọi tài khoản liên quan, chạy sau khi khóa `Room`.

**Đọc**
- **FR-019**: Thống kê gồm: tổng số user; số phòng theo 4 trạng thái; số trận `Finished` hôm nay và 7 ngày; lượt AI `global` hôm nay; XP ôn tập hôm nay. Ngày theo `VietnamDay`.
- **FR-020**: Danh sách user tìm theo email hoặc tên (không phân biệt hoa thường), có phân trang và thứ tự ổn định. Không trả `PasswordHash` hoặc `TokenVersion`.
- **FR-021**: Nhật ký có phân trang, mới nhất trước, kèm tên admin thực hiện.

**Giao diện**
- **FR-022**: Link và trang `/admin` chỉ hiện khi `user.role === 'admin'`. Mọi màn có đủ ba trạng thái tải/lỗi/rỗng.
- **FR-023**: Mỗi thao tác ghi đều có hộp xác nhận, khóa nút khi đang gửi và không tự gửi lại. RequestId giữ nguyên trong một lần mở hộp thoại.

### Key Entities
- **User**: thêm `Role`, `LockedAt`, `TokenVersion`.
- **AdminAction**: một thao tác ghi của admin, chỉ thêm. Đối tượng đích không có FK.
- **XpAdjustment**: nguồn XP thứ ba, gắn với đúng một `AdminAction`.
- **CoinTransaction**: thêm lý do `AdminAdjustment` và `AdminActionId`.

## Success Criteria
- **SC-001**: 100% endpoint admin có test 401, 403 và thành công.
- **SC-002**: Token cũ và quyền đã thu bị từ chối ngay ở request kế tiếp.
- **SC-003**: Bất biến Xu và XP đúng sau mọi thao tác admin, kể cả khi chạy đồng thời.
- **SC-004**: Không thao tác thất bại nào để lại nhật ký; không thao tác thành công nào thiếu nhật ký.
- **SC-005**: Cùng một RequestId chỉ đổi dữ liệu tối đa một lần.
- **SC-006**: Mỗi mutation M1–M47 làm đỏ đúng test nêu trong `plan.md`; khôi phục code thì test xanh lại.

## Ảnh hưởng khi XP giảm
- `LevelCalculator` là hàm thuần theo tổng XP nên tự trả cấp thấp hơn; không cần sửa công thức.
- Bảng xếp hạng đọc `TotalXp` nên thứ hạng đổi ngay; về 0 XP thì rời bảng (`TotalXp > 0`).
- Cấp trong phòng lấy từ snapshot: người đang xem thấy cấp cũ tới lần cập nhật kế tiếp. Phần thưởng trận cũ không đổi vì `RewardSettlement.FromStored` không tính lại cấp.
- Người dùng có thể được chúc mừng lên lại một cấp đã từng đạt.
- Trần XP ôn tập trong ngày không đổi: `PracticeXpDaily` không tính XP do admin chỉnh.

## Hạn chế đã biết
- **Người bị khóa giữa trận vẫn nhận XP/Xu cho điểm đã có** khi trận kết thúc (C2). Họ cũng vẫn được tính vào điều kiện đủ 2 tài khoản.
- Người bị khóa vẫn nằm trong sĩ số phòng, nên các câu họ chưa trả lời sẽ chạy hết giờ, trừ khi chủ phòng kết thúc sớm.
- Token phiên người chơi không có version: mở khóa xong thì dùng lại được nếu phòng còn chạy.
- Người bị khóa có thể bỏ JWT để vào phòng làm khách, nhưng khách không nhận thưởng.
- Kết nối mở sẵn của chủ phòng hoặc người chơi bị khóa vẫn **nhận** sự kiện cho đến khi ngắt (C1). Phòng `Lobby` của chủ phòng bị khóa không bắt đầu được, admin có thể xóa.
- **Khóa chủ phòng giữa trận không dừng trận.** Chủ phòng không điều khiển được nữa (kể cả kết thúc câu sớm). `GameTimerService` không kiểm tài khoản chủ phòng nên vẫn tự kết thúc câu khi hết giờ hoặc đủ người trả lời, tự chuyển câu sau 6 giây, tự kết thúc trận và tính thưởng như bình thường. Hành vi này được chấp nhận để người chơi không mất kết quả, và được chốt bằng test `Host_LockedMidMatch_TimerStillAdvancesQuestionsAndFinishesMatch` (chạy timer thật). Admin cũng không xóa được phòng này cho tới khi trận kết thúc (`room_live`).
- Request **không phải thao tác ghi của admin** đã qua xác thực trước khi bị khóa hoặc thu quyền vẫn chạy xong. Thao tác ghi của admin được kiểm lại sau khi lấy khóa, nên hai admin **không thể** khóa lẫn nhau cùng lúc (Đ1). Nếu việc khóa hoặc thu quyền chỉ bắt đầu sau khi thao tác ghi đã giữ khóa dòng admin thì nó phải chờ, và thao tác đó vẫn hoàn tất.
- Số trận đã kết thúc chỉ đếm phòng **còn lưu**: admin hoặc chủ phòng xóa phòng thì số này giảm.
- Lượt AI `global` gồm cả lượt gọi lỗi, vì hệ thống chỉ hoàn lượt của user.
- RequestId chỉ chặn gửi lại trong cùng một lần mở hộp thoại. Đóng rồi mở lại sẽ sinh RequestId mới, nên admin cần xem nhật ký trước khi thử lại.
- Không xóa được bằng SQL một tài khoản đã từng thực hiện thao tác admin (FK `RESTRICT`).
- Người vào phòng đúng lúc phòng bị xóa có thể lỡ thông báo; thao tác kế tiếp của họ sẽ báo lỗi.
- **Chủ phòng xóa phòng có thể gây deadlock hoặc 500** (có từ trước tính năng này, chưa sửa). Luồng admin không bị hai lỗi dưới đây. Đây là ưu tiên số 1 sau khi merge: gọi lại `LockRoomForDeletionAsync` trong luồng chủ phòng (`tasks.md`, mục Việc sau Admin). Nguyên nhân ở `plan.md`, mục Xóa phòng.
  - Deadlock `40P01` khi chồng với nộp ôn tập trên phòng đó, hoặc với chốt thưởng của phòng khác có chung người chơi. Postgres hủy một bên và rollback bên đó. Request HTTP bị hủy nhận 500; lệnh trên hub bị hủy thì client nhận `Error/unknown`.
  - `23503` → 500 cho bên nộp ôn tập nếu người ôn không có thưởng của phòng đó, ví dụ chủ phòng tự ôn mà không chơi.
- **Bắt đầu lượt ôn đúng lúc phòng bị xóa** (bởi admin hoặc chủ phòng) có thể gặp `23503` → 500: code đọc phòng rồi mới `INSERT` mà không khóa phòng. Kết luận này từ đọc code, chưa tái hiện.
- **Nộp lại một câu đã chấm sau khi phòng bị xóa** trả 404 `not_found`, không phát lại kết quả cũ, vì câu hỏi được kiểm trước bước phát lại.
- **Tổng kết lượt ôn sau khi phòng bị xóa** có thể hiện `answeredCount = 0` nhưng `correctCount > 0`: số câu đã làm chỉ đếm câu hỏi còn tồn tại, còn số câu đúng và XP tính theo các đáp án còn lưu. XP không bị mất.
- **Nộp đáp án trận đúng lúc phòng bị xóa** có thể nhận `Error/unknown` thay vì `not_found`: `SingleAsync` không thấy phòng sau khi chờ khóa nên ném lỗi. Phòng `InProgress` không xóa được, nên chỉ xảy ra khi đáp án đến muộn, lúc trận đã kết thúc. Kết luận này từ đọc code, chưa tái hiện.

## Ngoài phạm vi
API cấp quyền, xóa tài khoản, danh sách phòng, biểu đồ, xuất file, lọc nhật ký, khóa có thời hạn, lý do khóa, hoàn tác tự động.

## Các điểm đã chốt sau đợt 0

| # | Vấn đề | Đã chốt | Phương án đã loại |
|---|---|---|---|
| **Đ1** | Quyền admin có thể bị thu giữa lúc qua policy và lúc lấy được khóa | Kiểm lại dòng admin trong transaction, sau khi có khóa (FR-024). Đây là kiểm tra chống chạy đua, không thay policy; 403 của policy vẫn đứng trước rate limit | Không kiểm lại: hai admin có thể khóa lẫn nhau cùng lúc |
| **Đ2** | Hub cho kết nối ẩn danh nên `context.Fail()` không đủ để từ chối kết nối (C5) | Gắn policy vào `MapHub`, chỉ chặn khi có cờ "tài khoản bị từ chối". Frontend gọi `getMe()` khi host kết nối thất bại, để 401 đưa về đăng nhập thay vì thử lại 10 phút | Không từ chối kết nối, chỉ chặn ở `JoinRoom`: ít sửa hơn nhưng trái C5 |
| **Đ3** | `DELETE` có body không được hỗ trợ ổn định | Truyền `requestId` qua query: `DELETE /api/admin/rooms/{code}?requestId=` | `POST /api/admin/rooms/{code}/deletions` kèm body |
| **Đ4** | "7 ngày" gồm những ngày nào | Hôm nay và 6 ngày VN trước đó | 7 ngày trọn vẹn trước hôm nay |
