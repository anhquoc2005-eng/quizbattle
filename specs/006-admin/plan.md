# Implementation Plan: Trang quản trị

**Branch**: `feat/admin` | **Date**: 2026-11-30 | **Spec**: [spec.md](./spec.md)

## Summary

Thêm 3 cột vào `Users`, 1 cột vào `CoinTransactions`, 2 bảng (`AdminActions`, `XpAdjustments`) và 9 endpoint dưới `/api/admin`. `OnTokenValidated` đọc trạng thái tài khoản từ DB mỗi request rồi đặt role vào `HttpContext.Items` cho policy admin. Mỗi thao tác ghi là một transaction: khóa dòng → kiểm lại quyền admin → kiểm RequestId → kiểm nghiệp vụ → ghi dữ liệu và nhật ký → commit. Không thêm sự kiện SignalR.

## Technical Context

**Language/Version**: C# / .NET 8; TypeScript + React 18
**Storage**: PostgreSQL, một migration `AddAdmin`
**Dependencies**: production không thêm gói. `QuizBattle.Tests` thêm `Microsoft.AspNetCore.SignalR.Client` **8.0.34**, cùng phiên bản với `Mvc.Testing` đang dùng.
**Testing**: xUnit (Postgres thật qua `DatabaseFixture`, HTTP và hub qua `ApiFactory`); Vitest + jsdom
**Cấu hình mới**: không có

## Constitution Check (CLAUDE.md)

| Quy tắc | Đáp ứng |
|---|---|
| Controller/Hub → Service → Repository | `AdminController` → `IAdminService` → `IAdminRepository`. `OnTokenValidated` và hub gọi `IAccountAccessService`, không đụng `DbContext` |
| Không trả Entity | DTO riêng cho từng request/response |
| Khóa `Users` theo `Id` | Một câu `ORDER BY "Id" FOR UPDATE` cho admin và user đích |
| `Room` trước `Users` | Xóa phòng khóa `Rooms` trước, rồi lấy `FOR SHARE` trên admin và mọi tài khoản liên quan bằng một câu theo `Id` |
| Sự kiện SignalR cố định | Dùng lại `Error` |
| Thư viện mới phải được đồng ý | `SignalR.Client` chỉ ở test, đã được duyệt (C5); ghi vào dòng Test trong `CLAUDE.md` |
| Thiết kế true-black-flat | Dùng token, class và `ConfirmDialog` sẵn có |

## Schema (migration `AddAdmin`)

### `Users`
| Cột | Kiểu | Ràng buộc |
|---|---|---|
| `Role` | `varchar(20)` | `NOT NULL DEFAULT 'user'`, `CK_Users_Role`: `"Role" IN ('user','admin')` |
| `LockedAt` | `timestamptz` | `NULL` |
| `TokenVersion` | `int` | `NOT NULL DEFAULT 0` |

`UserRole` là enum, cần converter sang chữ thường như `PracticeXpReason`: `HasConversion<string>()` mặc định ghi `User`/`Admin` nên vi phạm CHECK.

### `AdminActions`
| Cột | Kiểu | Ràng buộc |
|---|---|---|
| `Id` | `uuid` | PK |
| `RequestId` | `uuid` | `NOT NULL`, unique `IX_AdminActions_RequestId` |
| `AdminUserId` | `uuid` | `NOT NULL`, FK `Users` **RESTRICT** |
| `Action` | `varchar(30)` | `NOT NULL` |
| `TargetUserId`, `TargetRoomId` | `uuid` | `NULL`, **không FK** |
| `TargetRoomCode` | `varchar(6)` | `NULL` |
| `Amount` | `int` | `NULL` |
| `Note` | `varchar(200)` | `NULL` |
| `CreatedAt` | `timestamptz` | `NOT NULL` |

- Index: `("CreatedAt" DESC, "Id" DESC)` để phân trang; index FK `AdminUserId`.
- `CK_AdminActions_Shape` chỉ cho ba dạng. Phần nào bắt buộc có giá trị đều ghi `IS NOT NULL`, vì CHECK của Postgres cho qua khi biểu thức ra NULL:

| `Action` | Bắt buộc có | Bắt buộc NULL |
|---|---|---|
| `lock_user`, `unlock_user` | `TargetUserId` | `TargetRoomId`, `TargetRoomCode`, `Amount`, `Note` |
| `delete_room` | `TargetRoomId`, `TargetRoomCode` | `TargetUserId`, `Amount`, `Note` |
| `adjust_coins`, `adjust_xp` | `TargetUserId`, `Amount <> 0`, `Note` | `TargetRoomId`, `TargetRoomCode` |

**Vì sao `RESTRICT`**: `CASCADE` xóa cả nhật ký, `SET NULL` làm mất người thực hiện. App không có chức năng xóa tài khoản nên `RESTRICT` chỉ ảnh hưởng thao tác SQL tay.

### `XpAdjustments`
`Id` PK; `UserId` FK `Users` CASCADE, có index; `Delta int` với `CK_XpAdjustments_Delta_NonZero`; `AdminActionId NOT NULL`, unique, FK `AdminActions` RESTRICT; `CreatedAt timestamptz`.

### `CoinTransactions`
Thêm `AdminActionId uuid NULL`, FK `AdminActions` RESTRICT và unique index có lọc `IS NOT NULL`. `CK_CoinTransactions_ReasonShape` mới:

```sql
   ("Reason" = 'MatchReward'  AND "Amount" > 0 AND "UserAvatarItemId" IS NULL     AND "AdminActionId" IS NULL)
OR ("Reason" = 'ShopPurchase' AND "Amount" < 0 AND "UserAvatarItemId" IS NOT NULL AND "AdminActionId" IS NULL)
OR ("Reason" = 'AdminAdjustment' AND "UserAvatarItemId" IS NULL AND "MatchRewardId" IS NULL
    AND "RoomId" IS NULL AND "AdminActionId" IS NOT NULL)
```

Dòng cũ có `AdminActionId` NULL nên vẫn hợp lệ. `CK_CoinTransactions_Amount_NonZero` giữ nguyên.

### Thứ tự lệnh trong migration
EF thường sinh `DROP CONSTRAINT` ở đầu và `ADD` ở cuối. Phải sửa tay: thêm cột → tạo bảng → tạo index/FK → `DROP CONSTRAINT "CK_CoinTransactions_ReasonShape"` → **ngay sau đó** `ADD` lại → bật RLS cho hai bảng mới (không policy, không `FORCE`). Không dùng `suppressTransaction`.

`Down` chỉ chạy được khi chưa có dòng `AdminAdjustment`, nếu không CHECK cũ sẽ bị vi phạm. Không chạy `Down` trên production.

## Xác thực và quyền

```
OnTokenValidated
  1. Đọc sub (Guid) và claim "tv": thiếu = 0; có nhưng không phải số nguyên = từ chối
  2. IAccountAccessService.GetAccessAsync(userId)
       → SELECT "LockedAt", "TokenVersion", "Role" ... WHERE "Id" = @id   (AsNoTracking, projection)
  3. Không có user, LockedAt khác NULL hoặc TokenVersion khác tv
       → Items[Rejected] = true; context.Fail(...)
  4. Hợp lệ → Items[Role] = role từ DB
```

- **Policy `Admin`**: yêu cầu đã đăng nhập **và** `(ctx.Resource as HttpContext)?.Items[Role]` là `Admin`. Đặt `[Authorize(Policy = "Admin")]` một lần ở `AdminController`. Ẩn danh → 401, user thường → 403 không có `code` (khác với `admin_revoked` của bước kiểm lại). Policy chạy trong `UseAuthorization`, **trước** `UseRateLimiter` (`Program.cs:181-182`), nên 403 không bao giờ bị tính lượt.
- **Policy `HubAccess`** gắn vào `MapHub<GameHub>`: đạt khi **không có** `Items[Rejected]`. Khách và JWT hết hạn không có cờ này nên giữ hành vi cũ. Policy này không yêu cầu đăng nhập.
- **Lỗi 401**: `UseStatusCodePages` trả ProblemDetails, không có `code`, như hiện tại. Ở `POST /api/rooms/{code}/players` (ẩn danh), `GetOptionalUserId()` ném 401 `token_invalid`, không biến người dùng thành khách.
- **DB lỗi**: `OnTokenValidated` không bắt exception nào, trừ trường hợp client hủy ở dòng dưới; kết quả phải là 500. Frontend chỉ xóa phiên khi gặp 401.
- **Client hủy request trong lúc kiểm tài khoản**: chỉ bắt `OperationCanceledException` **khi** `RequestAborted` đã bị hủy, rồi từ chối như tài khoản không hợp lệ (`Items[Rejected]` và `Fail`). Nếu để exception thoát ra, ASP.NET Core 8 trả 499 (không phải 500, và `GlobalExceptionHandler` không được gọi), nhưng `JwtBearerHandler` ghi một dòng Error vô nghĩa. Không dùng `CancellationToken.None`, vì khi DB chậm, request đã hủy vẫn chiếm kết nối. Không tắt log của `JwtBearerHandler`, vì sẽ che cả lỗi DB thật. Log của request bị hủy ở endpoint cần đăng nhập ghi 401 thay vì 499; client đã rời đi nên không nhận mã này.
- **Đăng nhập**: kiểm mật khẩu **trước**, rồi mới kiểm `LockedAt` và ném `ForbiddenException("...", "ACCOUNT_LOCKED")`. Nếu tài khoản bị khóa giữa lúc đọc user và phát token, token mang version cũ nên bị từ chối ở lần dùng đầu tiên.
- **Tên claim**: `tv`, kiểu số nguyên. Role **không** nằm trong JWT.

### Vì sao "thiếu claim = version 0" vẫn an toàn (C4)
`TokenVersion` bắt đầu từ 0 và chỉ tăng. Khóa lần đầu đưa version lên 1, nên token cũ không có claim (0) sẽ lệch version vĩnh viễn, kể cả sau khi mở khóa. Token sống 60 phút nên sau một giờ kể từ lúc deploy không còn token loại này.

### Chi phí: vì sao không cache
- Mỗi request REST có JWT thêm **một** truy vấn theo khóa chính, chỉ lấy 3 cột. Thời gian chủ yếu là một lượt đi về tới DB, vì backend và DB cùng vùng.
- `DbContext` trả kết nối về pool sau truy vấn, không giữ suốt request.
- WebSocket chỉ xác thực lúc kết nối: một lần ở `negotiate` và một lần ở bước nâng cấp. Các method host thêm một truy vấn mỗi lần gọi (C1).
- `SubmitAnswer` thêm một truy vấn khi người chơi có tài khoản, không thêm gì với khách. `JoinRoom` của người chơi không thêm truy vấn vì snapshot đã nạp `Users`.
- Request ẩn danh không thêm truy vấn.
- Cache dù chỉ vài giây cũng làm sai yêu cầu "có hiệu lực ngay", và khi có nhiều instance thì cần thêm cơ chế xóa cache chéo. Chỉ xem lại nếu đo được đây là điểm nghẽn.

## Real-time

| Tình huống | Cách xử lý |
|---|---|
| Kết nối mới với JWT của tài khoản bị khóa hoặc lệch version | Policy `HubAccess` → 401 ngay ở `negotiate` |
| Chủ phòng bị khóa khi đã kết nối | Trước `JoinRoom` (host), `StartGame`, `EndQuestion`, `NextQuestion`, hub gọi `IAccountAccessService.EnsureActiveAsync(userId, tv)`. Không đạt → `AccountRejectedException` → `Error/unauthorized` rồi `HubException: ACCOUNT_REJECTED` |
| Người chơi có tài khoản bị khóa | `JoinAsPlayerAsync` kiểm `snapshot.Users`; `SubmitAnswerSnapshot` có thêm `IsAccountLocked`, service kiểm trước khi chấm → `AccountRejectedException`, client nhận như dòng trên |
| Khách | Không kiểm tài khoản |
| Phòng `Lobby` bị xóa | Sau khi commit, `GameBroadcaster.RoomDeletedAsync(code)` gửi `Error { JoinRoom, not_found, "Phòng đã bị quản trị viên xóa." }` tới group. Lỗi gửi chỉ ghi log, API vẫn trả 204 vì phòng đã xóa |

Kiểm tra tài khoản dùng **cùng một hàm** cho REST và hub (so cả `LockedAt` lẫn `TokenVersion`), nên khóa rồi mở khóa cũng không làm kết nối cũ dùng lại được.

**C1: kiểm mỗi lần gọi hay ngắt kết nối?** Ngắt kết nối cần ánh xạ user → connection trong RAM; cách này bỏ sót tài khoản bị khóa bằng SQL và kết nối ở instance khác. Kiểm từ DB đúng trong cả hai trường hợp. Đổi lại, kết nối cũ vẫn nhận sự kiện. Không dùng `GameHubExceptionFilter` để kiểm quyền; filter này chỉ chuyển exception thành `Error`. Không ném `ForbiddenException` trong hub, vì filter sẽ chuyển nó thành `unknown`.

**Lỗi client nhận được khi tài khoản bị từ chối.** Filter vốn bắt mọi lỗi, gửi `Error` rồi trả `null`, nên `invoke` ở client vẫn "thành công". Với `AccountRejectedException`, filter gửi `Error` như quy ước chung (`unauthorized`, kèm thông báo tiếng Việt) **rồi** ném `HubException("ACCOUNT_REJECTED")`. Các lỗi khác giữ nguyên cách cũ. SignalR luôn thêm câu mở đầu, không bỏ được; chuỗi đầy đủ ở client là:

`An unexpected error occurred invoking '<Method>' on the server. HubException: ACCOUNT_REJECTED`

Phần để phân biệt là `HubException: ACCOUNT_REJECTED` ở **cuối** chuỗi. Lỗi ngoài dự kiến không có phần này. Đợt 9 đã chứng minh chuỗi này bằng client JS thật (`@microsoft/signalr` 10.0.11 trên Node, backend thật, tài khoản bị khóa thật) với `JoinRoom` của chủ phòng, `StartGame`, `EndQuestion` và `NextQuestion`. `JoinRoom` của người chơi và `SubmitAnswer` dùng chung bộ lọc lỗi nên không chạy riêng. Đối chứng: lỗi nghiệp vụ không làm `invoke` thất bại; gọi `invoke` khi đã ngắt kết nối ra chuỗi `Cannot send data if the connection is not in the 'Connected' State.` Dùng chung một mã cho mọi lý do (bị khóa, lệch version, tài khoản không tồn tại); lý do cụ thể do `getMe()` và màn đăng nhập cho biết.

**Frontend (đợt 9)**
- *Căn cứ để gọi `getMe()` (Đ2)*, chỉ áp dụng cho **chủ phòng** (kết nối không có `sessionToken`):

  | Tình huống | Dấu hiệu | Xử lý |
  |---|---|---|
  | Đã kết nối, `invoke` thất bại | Thông báo lỗi **kết thúc bằng** `HubException: ACCOUNT_REJECTED` (hàm thuần trong `sessionErrors.ts`, có test) | Gọi `getMe()` ngay |
  | `start()` hoặc tự kết nối lại thất bại | **Không có mã nào đáng tin**: client JS không cho đọc mã HTTP của `negotiate` hay của bước bắt tay WebSocket | Gọi `getMe()` sau **mỗi** lần thất bại, không dò chuỗi lỗi |

  `getMe()` trả 401 thì client chung xóa phiên và về đăng nhập; kết quả khác thì không xóa phiên. Người chơi **không** gọi `getMe()`: `JoinRoom` bị từ chối thì luồng `Error/unauthorized` sẵn có đưa về `/join`, `SubmitAnswer` bị từ chối thì hiện thông báo.
- *Đã sửa vì `invoke` giờ có thể thất bại*: hai lần gọi `JoinRoom` (lần đầu và sau khi tự kết nối lại) dùng chung một hàm. Bị từ chối thì không coi là mất kết nối; nếu client đang `Reconnecting` thì để nó tự nối lại; các lỗi khác vẫn là mất kết nối. `LiveLobby`, `LiveQuestion`, `PlayQuestion` không báo "Mất kết nối" khi bị từ chối, vì sự kiện `Error` đã hiện lý do.
- *Kết nối bị từ chối*: `@microsoft/signalr` 10.0.11 bọc lỗi `negotiate` thành `FailedToNegotiateWithServerError`, không còn `statusCode`. Không dò chuỗi lỗi. Khi là host (không có `sessionToken`) và một lần thử thất bại (`start()`, hoặc một lần tự kết nối lại), gọi `getMe()`. Với tự kết nối lại, dấu hiệu là `previousRetryCount > 0` trong chính sách thử lại. **Không** dùng `retryReason`, vì SignalR luôn truyền nó, kể cả khi vừa rớt mạng và chưa thử lại lần nào. Gặp 401 thì client chung xóa phiên và `ProtectedRoute` đưa về đăng nhập; lỗi mạng/5xx thì tiếp tục thử như cũ. Không gọi `getMe()` mới khi lần trước chưa xong.
- *Phòng bị xóa*: PlayPage chuyển về `/join` kèm `notice` là thông báo từ server. RoomLivePage thay phòng chờ bằng thông báo và link về `/dashboard`. `getScreen` kiểm trường hợp này đầu tiên, kể cả khi đã có `RoomState` hay vừa mất kết nối. Mã phòng sai và phòng của người khác cũng ra `JoinRoom/not_found` nên dùng chung màn này; không có nút "Thử lại" vì thử lại thường không giải quyết được.

## API

Tất cả dùng `[Authorize(Policy = "Admin")]` và `[EnableRateLimiting("admin")]` ở cấp controller. Lỗi chung: 401, 403, 429 `ADMIN_RATE_LIMIT`.

| Endpoint | Đầu vào | Thành công | Lỗi riêng |
|---|---|---|---|
| `GET /api/admin/stats` | | 200 `AdminStatsDto` | |
| `GET /api/admin/users` | `search?` (≤ 100), `page=1`, `pageSize=20` (≤ 50) | 200 `PagedResult<AdminUserDto>` | 400 `invalid_search`, `invalid_page` |
| `POST /api/admin/users/{id}/lock` | `{ requestId }` | 204 | 404 `user_not_found`; 409 `cannot_target_self`, `already_locked` |
| `POST /api/admin/users/{id}/unlock` | `{ requestId }` | 204 | 404 `user_not_found`; 409 `not_locked` |
| `POST /api/admin/users/{id}/coin-adjustments` | `{ requestId, delta, note }` | 200 `{ coinBalance }` | 400 `invalid_delta`, `invalid_note`; 404 `user_not_found`; 409 `cannot_target_self`, `insufficient_balance`, `amount_overflow` |
| `POST /api/admin/users/{id}/xp-adjustments` | `{ requestId, delta, note }` | 200 `{ totalXp, level }` | 400 `invalid_delta`, `invalid_note`; 404 `user_not_found`; 409 `cannot_target_self`, `insufficient_xp`, `amount_overflow` |
| `GET /api/admin/rooms/{code}` | | 200 `AdminRoomDto` | 404 `room_not_found` |
| `DELETE /api/admin/rooms/{code}` | query `requestId` | 204 | 404 `room_not_found`; 409 `room_live` |
| `GET /api/admin/actions` | `page=1`, `pageSize=20` (≤ 50) | 200 `PagedResult<AdminActionDto>` | 400 `invalid_page` |

Mọi thao tác ghi còn có 400 `invalid_request_id`, 403 `admin_revoked` và 409 `duplicate_request`.

**DTO**
- `AdminStatsDto`: `totalUsers`, `roomsByStatus { draft, lobby, inProgress, finished }`, `finishedMatchesToday`, `finishedMatchesLast7Days`, `aiCallsToday`, `practiceXpToday`.
- `AdminUserDto`: `id`, `email`, `displayName`, `role`, `isLocked`, `lockedAt`, `level`, `totalXp`, `coinBalance`, `createdAt`.
- `AdminRoomDto`: `code`, `topic`, `status`, `hostDisplayName`, `playerCount`, `createdAt`.
- `AdminActionDto`: `id`, `adminUserId`, `adminDisplayName`, `action`, `targetUserId`, `targetRoomCode`, `amount`, `note`, `createdAt`.
- `PagedResult<T>`: `items`, `page`, `pageSize`, `totalCount`.

**Quy ước**
- `requestId`, `delta`, `note` khai báo nullable và kiểm trong service, để trường bị thiếu vẫn có `code`. JSON sai kiểu (ví dụ `delta: 1.5`) hoặc `requestId` trên query không phải uuid vẫn là lỗi 400 mặc định của ASP.NET, không có `code`.
- Tìm kiếm: `ILIKE` trên `Email` hoặc `DisplayName`, escape `\`, `%`, `_`. Sắp theo `CreatedAt DESC, Id`. Chưa thêm index trigram: chỉ xem lại khi số user đủ lớn để tìm kiếm chậm.
- Phân trang: giới hạn `page` để `(page - 1) * pageSize` không tràn `int`; vượt giới hạn → `invalid_page`.
- **Rate limit**: cửa sổ cố định, 60 request/phút theo `sub`. Đủ cho thao tác tay (mỗi lần mở trang mất vài request) và vẫn chặn được script chạy hàng loạt.
- **Thống kê**: `today = VietnamDay.DayOf(now)`. Trận hôm nay: `Status = Finished` và `EndedAt` trong `[NextResetAt(today - 1), NextResetAt(today))`. 7 ngày: thay cận dưới bằng `NextResetAt(today - 7)`. Đổi cận sang UTC trước khi truy vấn, vì Npgsql chỉ nhận `DateTimeOffset` có offset 0 cho `timestamptz`. Lượt AI: `AiUsageDaily(today, AiQuotaScopes.Global)`. XP ôn tập: `SUM(PracticeXpDaily.Xp)` của `today`. Không có dòng thì trả 0.

## Transaction

### Thao tác lên user (khóa, mở khóa, chỉnh Xu, chỉnh XP)
```
Service: kiểm đầu vào (400); kiểm tự nhắm mình trừ khi mở khóa (409)       -- chưa mở transaction
BEGIN (READ COMMITTED)
 1. SELECT * FROM "Users" WHERE "Id" = ANY(@admin, @target) ORDER BY "Id" FOR UPDATE
 2. Kiểm lại dòng admin vừa khóa: Role = admin, LockedAt IS NULL, TokenVersion = tv
       không đạt → 403 admin_revoked, rollback, không ghi nhật ký
 3. RequestId đã có trong AdminActions → 409 duplicate_request
 4. Không có user đích → 404
 5. Kiểm nghiệp vụ: already_locked / not_locked / insufficient_*
 6. Sửa Users; thêm AdminAction và CoinTransaction hoặc XpAdjustment (nếu có)
 7. SaveChanges; COMMIT
    Vi phạm IX_AdminActions_RequestId → rollback, 409 duplicate_request
```

Mở khóa không cần kiểm tự nhắm mình: người đang gọi được API chắc chắn không bị khóa khi xác thực, nên sẽ nhận `not_locked`.

**Vì sao khóa cả dòng admin**: khi thêm `AdminActions`, FK lấy `FOR KEY SHARE` trên dòng admin, xung đột với `FOR UPDATE`. Nếu chỉ khóa user đích:
- A chỉnh B giữ khóa B và chờ A, B chỉnh A giữ khóa A và chờ B → deadlock `40P01`.
- Kết thúc trận khóa `Users` theo `Id` cũng tạo vòng chờ tương tự khi trận có cả admin và user đích.

Một câu khóa cả hai theo `Id` giữ đúng thứ tự mà `CLAUDE.md:60` yêu cầu.

### Kiểm lại quyền admin sau khi có khóa (Đ1, FR-024)
- **Vì sao cần**: policy đọc quyền **trước** khi request chờ khóa. A và B khóa lẫn nhau thì cả hai đều qua policy. Khi đã xếp hàng ở khóa, bên chạy sau thấy mình vừa bị khóa và nhận 403 `admin_revoked`.
- **Ở đâu**: trong `AdminRepository`, cùng transaction. Controller chỉ truyền `userId` và `tv` của token xuống; controller và service không kiểm role. Dùng lại hàm so `LockedAt`/version của REST và hub, rồi kiểm thêm `Role`.
- **Không thay policy**: user thường vẫn bị policy chặn trước rate limit, không tới được bước này.
- **Dữ liệu phải mới**: dùng chính dòng mà câu khóa trả về. Ở READ COMMITTED, sau khi hết chờ, Postgres trả về phiên bản mới nhất của dòng. Trước câu khóa, `DbContext` không được theo dõi (track) entity `User` đó, vì EF sẽ giữ giá trị cũ của entity đã theo dõi. Bước xác thực dùng projection nên không theo dõi entity nào. `EnsureNotTracked` kiểm điều này **trước khi mở transaction**: nếu đã theo dõi dòng admin hoặc dòng đích thì ném `InvalidOperationException` (lỗi lập trình, 500), chưa khóa và chưa ghi gì. `User` khác được theo dõi thì không ảnh hưởng.
- **Đứng trước RequestId**: admin đã mất quyền không được biết thêm thông tin, kể cả RequestId đã tồn tại hay chưa.

**Vì sao kiểm RequestId sau khi có khóa**: hai request trùng của cùng một admin phải xếp hàng ở khóa. Request sau chạy câu lệnh mới (READ COMMITTED) nên thấy dòng vừa commit và trả `duplicate_request`, không trả nhầm `already_locked`. Unique index vẫn cần cho trường hợp **hai admin khác nhau**, nhắm hai user khác nhau, dùng cùng RequestId: họ không chung khóa nào, nên phải bắt lỗi `23505` để trả 409 thay vì 500.

**Cộng số**: cộng bằng `long` rồi mới kiểm. Kết quả âm → `insufficient_*`; vượt `int.MaxValue` → 409 `amount_overflow`, không để số bị tràn.

### Thứ tự khóa dòng của mọi luồng chạm `Users`
"KEY SHARE" là khóa do FK tự lấy khi INSERT, và cả khi một dòng bị sửa lần hai trong cùng transaction (xem mục Xóa phòng). Nó xung đột với `FOR UPDATE` và với `DELETE`, nhưng không xung đột với `FOR SHARE` hay với `UPDATE` cột không phải khóa. Unique index **một phần** không được tính là khóa cho FK, nên đổi `PracticeSessions.RoomId` không xung đột với KEY SHARE.

| Luồng | Khóa theo thứ tự |
|---|---|
| Admin chỉnh Xu/XP (`AdminRepository.ExecuteOnUserAsync`) | `Users` {admin, đích}, `ORDER BY "Id" FOR UPDATE` → INSERT `AdminActions` (KEY SHARE dòng admin, đã giữ) → INSERT `CoinTransactions`/`XpAdjustments` (KEY SHARE dòng đích, đã giữ, và `AdminActions` vừa tạo). Không chạm `Rooms` |
| Admin khóa/mở khóa (cùng hàm) | `Users` {admin, đích}, `ORDER BY "Id" FOR UPDATE` → INSERT `AdminActions` |
| Mua đồ (`AvatarRepository.PurchaseAsync`) | 1 dòng `Users` của mình `FOR UPDATE` → `UserAvatarItems` (KEY SHARE `AvatarItems`) → `CoinTransactions` |
| Lưu nhân vật (`SaveUserAvatarAsync`) | Không `FOR UPDATE`, không ghi `Users`. INSERT lần đầu lấy KEY SHARE 1 dòng `Users` của mình và các `AvatarItems`; các lần sau là UPDATE, không chạm `Users` |
| Nộp đáp án ôn tập (`PracticeRepository.SubmitAnswerAsync`) | 1 dòng `Users` của mình `FOR UPDATE` → upsert `PracticeXpDaily` → INSERT `PracticeAnswers` (KEY SHARE `PracticeSessions`, `Questions`), UPDATE `PracticeSessions` và `Users` |
| Chốt thưởng cuối trận (`GameRepository.LockRoomAsync`) | 1 dòng `Rooms` `FOR UPDATE` → **mọi** `Users` là người chơi có tài khoản, `ORDER BY "Id" FOR UPDATE` → `MatchRewards`/`CoinTransactions` (FK chỉ chạm các dòng đã giữ). Chủ phòng không bị khóa nếu không phải người chơi |
| Vào phòng (`JoinPlayerAsync`) | 1 dòng `Rooms` `FOR UPDATE` → INSERT `Players` (KEY SHARE 1 dòng `Users`). Vào lại chỉ UPDATE `Players` |
| Nộp đáp án trong trận | 1 dòng `Rooms` `FOR SHARE`; chỉ đọc thường `Users`, không khóa |
| Tạo phòng; bắt đầu lượt ôn tập | Không khóa tường minh. INSERT lấy KEY SHARE 1 dòng `Users` (lượt ôn tập thêm `Rooms`) |
| Đăng ký; xác thực | INSERT dòng mới; chỉ đọc |
| **Admin xóa phòng** (`AdminRepository.DeleteRoomAsync`, qua `LockRoomForDeletionAsync`) | 1 dòng `Rooms` `FOR UPDATE` → đọc danh sách Id → `Users` {admin, người có `MatchRewards`, người có `PracticeSessions` của phòng}, một câu `ORDER BY "Id" FOR SHARE` → `DELETE Rooms`: CASCADE và SET NULL, KEY SHARE `Users` của dòng thưởng (đã giữ) → INSERT `AdminActions` (KEY SHARE dòng admin, đã giữ) |
| **Chủ phòng xóa phòng** (`RoomRepository.DeleteDeletableAsync`, qua `LockRoomForDeletionAsync` với `requiredHostUserId`) | Như admin xóa phòng, actor là chủ phòng: 1 dòng `Rooms` `FOR UPDATE` → phòng của người khác thì coi như không có (404) và chỉ khóa dòng actor → `Users` {chủ phòng, người có thưởng, người có lượt ôn}, một câu `ORDER BY "Id" FOR SHARE` → kiểm `Draft`/`Finished` (409) → `DELETE Rooms`. Không ghi nhật ký |

**Cặp có thể deadlock** (cần ít nhất hai luồng giữ một dòng rồi chờ dòng khác):
- **Chốt thưởng × chỉnh Xu/XP, khi trận có cả admin và đích** là cặp nguy hiểm nhất, vì cả hai đều khóa nhiều dòng `Users`. Chốt thưởng **có** khóa theo `Id`, thao tác admin cũng vậy và không chờ `Rooms`, nên không tạo vòng chờ. Nếu chỉ khóa đích (M6) mà admin.Id < đích.Id thì có vòng chờ: thao tác admin giữ đích, chờ dòng admin ở FK; chốt thưởng giữ dòng admin, chờ đích. Chốt thưởng khóa ngược `Id` (M20) cũng gây deadlock.
- **Admin × admin** và **hai phòng có chung người chơi cùng chốt thưởng**: an toàn nhờ cùng thứ tự `Id`.
- **Mua đồ hoặc ôn tập × luồng khóa nhiều dòng**: an toàn vì mỗi luồng này chỉ giữ 1 dòng `Users`, sau đó không chờ thêm dòng nào mà luồng kia giữ.
- **Vào phòng × chốt thưởng**: cùng một phòng thì xếp hàng ở `Rooms`; khác phòng thì vào phòng chỉ chờ 1 dòng `Users` và không ai chờ `Rooms` mà nó giữ.
- **Xóa phòng × các luồng khác**: xem bảng ở mục Xóa phòng.

### Xóa phòng
```
BEGIN (READ COMMITTED)
 LockRoomForDeletionAsync:
 1. SELECT * FROM "Rooms" WHERE "Code" = @code FOR UPDATE
 2. ids = {admin} ∪ MatchRewards."UserId" ∪ PracticeSessions."UserId" của phòng   -- đọc SAU bước 1; không có phòng thì chỉ {admin}
 3. SELECT * FROM "Users" WHERE "Id" = ANY(@ids) ORDER BY "Id" FOR SHARE
 4. Kiểm lại dòng admin như trên → 403 admin_revoked
 5. RequestId đã có → 409 duplicate_request          -- kể cả khi bước 1 không thấy phòng
 6. Không có phòng → 404
 7. Status = InProgress → 409 room_live
 8. DELETE phòng; thêm AdminAction (TargetRoomId, TargetRoomCode)
 9. SaveChanges; COMMIT                              -- bắt 23505 như trên
Sau commit, nếu trạng thái trước khi xóa là Lobby → RoomDeletedAsync(code)
```

- Bước 5 đứng trước bước 6 vì lần gửi lại luôn thấy phòng đã mất.
- `JoinPlayer`, `StartGame` và timer cũng khóa dòng phòng bằng `FOR UPDATE`, nên trạng thái đọc sau khi có khóa là trạng thái mới nhất. Ai xếp hàng ở khóa `FOR UPDATE` này tới khi phòng bị xóa thì nhận 404.
- `ExecuteDeleteAsync` chạy ngay trong transaction đang mở.
- Bước 1–3 nằm trong hàm dùng chung `LockRoomForDeletionAsync`, luồng chủ phòng cũng gọi hàm này. Luồng chủ phòng truyền thêm `requiredHostUserId`: phòng của người khác được coi như không có **ngay sau bước 1**, nên người không phải chủ phòng không khóa `Users` của ai ngoài chính mình. Hàm báo lỗi nếu chưa mở transaction, vì khi đó khóa bị nhả ngay sau mỗi câu. Entity trả về không được theo dõi nên luôn là bản mới nhất, không cần `EnsureNotTracked`.
- **Danh sách Id phải đọc sau khi khóa phòng.** Thêm thưởng hay lượt ôn cho phòng đều cần KEY SHARE trên dòng phòng, nên sau bước 1 danh sách không thể tăng. Nếu đọc trước, một lượt ôn vừa commit trong lúc chờ khóa phòng sẽ bị sót (M24).

**Vì sao phải khóa cả tài khoản của người khác**

Quy tắc của Postgres: khi một dòng bị `UPDATE`, FK nào không đổi giá trị thì được bỏ qua, **trừ khi** phiên bản cũ của dòng do chính transaction này tạo ra. Vì vậy, dòng bị `UPDATE` **lần hai trong cùng transaction** sẽ bị kiểm lại **mọi** FK (khác NULL), kể cả FK không đổi. Mỗi lần kiểm lấy KEY SHARE trên dòng được trỏ tới.

Các bảng bị `UPDATE` từ hai lần trở lên trên cùng một dòng khi xóa phòng: **hiện chỉ có `MatchRewards`**.
1. `Rooms` → CASCADE `Players` → SET NULL `MatchRewards.PlayerId`.
2. `Rooms` → SET NULL `MatchRewards.RoomId`. Lúc này FK `UserId` bị kiểm lại nên Postgres lấy KEY SHARE trên `Users`.

Hai lần sửa này chỉ xảy ra khi `PlayerId` khác NULL, như dữ liệu thật. Dữ liệu mẫu thiếu `PlayerId` sẽ che mất deadlock.

Nếu chỉ khóa dòng admin (thiết kế cũ, M21), có hai vòng chờ. Cả hai đã được tái hiện trên Postgres 16:
- **Nộp ôn tập**: bên nộp giữ `Users` của mình và chờ `Questions` (FK của `PracticeAnswers`). Bên xóa đã xóa `Questions` và chờ `Users`.
- **Chốt thưởng phòng khác có chung người chơi**: bên chốt khóa `Users` theo `Id` tăng dần, còn bên xóa giữ một dòng `Id` lớn (admin, hoặc dòng thưởng đầu tiên) rồi chờ dòng `Id` nhỏ. Vòng chờ này có thể xảy ra ngay cả khi admin không chơi trận nào.

Người ôn **không có thưởng** (chủ phòng tự ôn mà không chơi) không nằm trong vòng chờ, nhưng câu hỏi bị xóa giữa lúc đọc và lúc `INSERT` nên gặp `23503` → 500. Vì vậy danh sách khóa phải có cả người có `PracticeSessions` (M22). Với cách khóa hiện tại, người đang nộp hoàn tất trước, hoặc chờ ở `Users` rồi nhận 404.

**Vì sao `FOR SHARE`, không phải `FOR UPDATE`.** `FOR SHARE` đủ để chặn mọi thay đổi trên dòng admin (khóa, thu quyền, đổi version) cho tới khi commit, và đủ để xung đột với `FOR UPDATE` của ôn tập, chốt thưởng. Bắt đầu lượt ôn có thể giữ KEY SHARE trên `Users` rồi chờ `Rooms`; nếu lệnh xóa dùng `FOR UPDATE` thì tạo vòng chờ mới. Xóa phòng không ghi vào `Users` nên không nâng cấp khóa.

**Xóa phòng × từng luồng** (T046b chạy thật (a) khi khác phòng, (b), (d) và (e); mỗi ca 40 vòng, đủ hai thứ tự)

| Cặp | Cách hai bên gặp nhau | Kết luận |
|---|---|---|
| (a) Chốt thưởng **cùng** phòng | Cả hai khóa `Rooms` `FOR UPDATE` trước | Xếp hàng ở `Rooms`. Chốt xong phòng thành `Finished` rồi xóa được; xóa trước thì nhận `room_live`. Chỉ phân tích, không có test đồng thời riêng |
| (a) Chốt thưởng phòng **khác**, admin có hoặc không là người chơi | Không chung `Rooms`, chung `Users` | Cả hai khóa `Users` bằng một câu theo `Id`, nên không có vòng chờ. Lúc xóa, mọi dòng `Users` mà FK cần đã được giữ. Khóa kiểu cũ thì **deadlock** |
| (b) Vào phòng | Cả hai khóa `Rooms` trước; vào phòng chỉ cần KEY SHARE 1 dòng `Users` | Xếp hàng ở `Rooms`, bên vào sau nhận 404. KEY SHARE không xung đột với `FOR SHARE` |
| (c) Nộp đáp án trong trận | Nộp lấy `Rooms` `FOR SHARE`, không khóa `Users` | Xếp hàng ở `Rooms`, không deadlock. Phòng bị xóa trong lúc chờ thì `SingleAsync` ném lỗi (xem Hạn chế đã biết). Chỉ phân tích, không có test đồng thời riêng |
| (d) Chủ phòng xóa cùng phòng | `DELETE` của chủ phòng cũng phải khóa dòng `Rooms` | Bên sau xếp hàng ở `Rooms` rồi nhận 404. Hai luồng dùng chung `LockRoomForDeletionAsync` nên khóa cùng thứ tự |
| (e) Nộp ôn tập trên phòng đó | Nộp: `Users` `FOR UPDATE` → KEY SHARE `PracticeSessions`, `Questions`. Xóa: `Users` `FOR SHARE` → `Questions` → `PracticeAnswers.QuestionId` và `PracticeSessions.RoomId` về NULL | Xếp hàng ở `Users`, không deadlock và không có `23503`. `UPDATE RoomId` **không** xung đột với KEY SHARE (unique index một phần). Khóa kiểu cũ thì **deadlock**, hoặc `23503` nếu người ôn không có thưởng |

**Khi thêm FK mới.** `AdminRoomDeletionForeignKeyTests` đọc `pg_constraint` và so mọi FK trỏ tới `Rooms`, `Players`, `Questions`, `Answers` với danh sách cố định. Nó cũng kiểm rằng chỉ `MatchRewards` bị sửa hai lần, và `MatchRewards` chỉ trỏ tới `Players`, `Rooms`, `Users`. Khi test đỏ, phải xem lại danh sách khóa trước khi sửa danh sách trong test.

**FK khi xóa phòng (đã đối chiếu với các file Configuration)**

| Bảng | Khi xóa phòng | Ảnh hưởng bất biến |
|---|---|---|
| `Questions`, `Players`, `Answers` | CASCADE | Không phải nguồn XP/Xu |
| `MatchRewards` (`PlayerId`, rồi `RoomId`) | SET NULL, hai lần sửa trên cùng dòng | Dòng và `Xp` còn nguyên |
| `CoinTransactions.RoomId` | SET NULL | Dòng và `Amount` còn nguyên |
| `PracticeSessions.RoomId` | SET NULL | Không chứa XP |
| `PracticeAnswers.QuestionId` | SET NULL | Dòng và `XpAwarded` còn nguyên |
| `AdminActions.TargetRoomId` | Không FK | Nhật ký còn nguyên |

`PracticeAnswers.SessionId` không đổi vì lượt ôn tập không bị xóa.

## Project Structure (dự kiến, chưa tạo)

```
backend/
  QuizBattle.Domain/
    Entities/AdminAction.cs, XpAdjustment.cs; Enums/UserRole.cs, AdminActionType.cs
  QuizBattle.Application/
    Auth/IAccountAccessService.cs, AccountAccessService.cs
    Common/ForbiddenException.cs
    Admin/IAdminService.cs, AdminService.cs, IAdminRepository.cs, DTO
  QuizBattle.Infrastructure/Persistence/
    AdminRepository.cs                    # cờ/hook internal chỉ test dùng
    RoomDeletionLock.cs                   # LockRoomForDeletionAsync, dùng chung cho mọi luồng xóa phòng
    Configurations/AdminAction*, XpAdjustment*; Migrations/…AddAdmin
  QuizBattle.Api/
    Controllers/AdminController.cs; Extensions/AccountAccessItems.cs
    Program.cs, Hubs/GameHub.cs, Hubs/GameBroadcaster.cs
frontend/src/
  api/admin.ts, types/admin.ts, hooks/useAdmin*.ts, validation/adminAdjustment.ts
  components/AdminRoute.tsx
  pages/AdminPage/ (AdminPage, AdminStats, AdminUsers, AdminUserRow, AdminRooms, RoomDetails, AdminActions, LockDialog, AdjustDialog, WriteResult, Pager)
```

## Frontend
- `AuthUser` có thêm `role: 'user' | 'admin'`. Phiên cũ trong `localStorage` có thể thiếu `role`; điều kiện `role === 'admin'` sẽ ẩn link cho tới khi `/api/auth/me` trả về. Sửa `role` trong `localStorage` chỉ làm hiện giao diện; server vẫn trả 403.
- `AppHeader` thêm link ở **cả** menu điện thoại và thanh desktop, ở đợt 10 cùng lúc với route `/admin`. `AdminRoute` nằm trong `ProtectedRoute`; người không phải admin thấy trang không tìm thấy.
- Gặp 403 giữa phiên vì quyền vừa bị thu: trang báo không còn quyền, không đăng xuất.
- Mọi thao tác ghi dùng `ConfirmDialog` sẵn có, thêm `children` (ô nhập, lỗi) và khóa cả nút Hủy khi đang gửi. `AdjustDialog` có hai bước: nhập, rồi xem lại người nhận, loại, số lượng và ghi chú. Chỉ bước hai mới gửi; cú bấm thứ hai của một lần bấm đúp vào "Tiếp tục" bị bỏ qua.
- `useAdminWrite` quản lý một hộp thoại từ lúc mở tới lúc có kết quả. Khi có thao tác đang gửi, mọi nút mở thao tác ghi đều bị khóa, kể cả khi trình duyệt đã tự đóng hộp. Kết quả hiện trên trang sau khi hộp đóng.
- **Chưa rõ kết quả** (lỗi mạng hoặc 5xx): khóa sửa nội dung tới khi đóng hộp, kể cả khi lần gửi lại nhận 409 hay 429; chỉ cho gửi lại y nguyên hoặc hủy. Nếu cho sửa rồi gửi cùng RequestId, server sẽ trả `duplicate_request` và admin tưởng nội dung mới đã được áp dụng. Hủy xong, trang vẫn nhắc xem nhật ký.
- Mutation đặt `networkMode: 'always'`. Mặc định TanStack Query chờ có mạng rồi tự gửi, khi đó thao tác có thể chạy sau khi admin đã bỏ đi.
- Nút trong nội dung trang và trong hộp thoại cao ít nhất 44px ở mọi kích thước, nhờ một class trên `<main>`: `[&_.btn]:min-h-[44px]`. Không dùng `min-h-11`, vì `html` đặt cỡ chữ 14px nên class này chỉ cho 38.5px. Thanh đầu trang giữ 36px trên desktop theo CLAUDE.md.
- Báo mất quyền đọc từ cache của TanStack Query, qua `notifyManager.batchCalls` để không cập nhật trang giữa lúc render.
- `crypto.randomUUID()` được gọi khi **mở** hộp thoại, không gọi khi bấm gửi. API này cần HTTPS hoặc `localhost`, nên thử trên điện thoại qua IP LAN bằng HTTP sẽ không chạy. Mutation đặt `retry: false`.
- Khi gặp `duplicate_request`, báo "Thao tác này đã được ghi nhận trước đó", tải lại danh sách và nhật ký, không báo là thất bại.
- Danh sách user là thẻ trên điện thoại, bảng không kẻ sọc trên desktop. `accent` chỉ dùng cho số liệu. Không dùng gradient, bóng hay icon trong vòng tròn.

## Kế hoạch test

Test DB cần `QUIZBATTLE_TEST_DB`. Biến này không có trong `.env`, nên ghép từ `POSTGRES_USER` và `POSTGRES_PASSWORD` với `Host=localhost;Port=5433;Database=postgres` (DB `postgres` như CI). Không in chuỗi này ra log. Trước khi báo cáo phải xác nhận số test bị bỏ qua là **0**.

### Test hub bằng kết nối thật
- `HttpMessageHandlerFactory = _ => Factory.Server.CreateHandler()`.
- **Bắt buộc dùng WebSocket**: `Transports = WebSockets`, `SkipNegotiation = true` (client không thể đổi sang transport khác; test còn kiểm đã mở đúng một WebSocket) và `WebSocketFactory` dùng `Factory.Server.CreateWebSocketClient()`. Với Long Polling, mỗi request đều qua `OnTokenValidated`; sau khi khóa, chính request đó bị 401 nên test vẫn xanh dù đã bỏ bước kiểm trong hub (che M12).
- Khi dùng `WebSocketFactory` tùy chỉnh, tự gắn `access_token` vào query của URL. Cách này cũng kiểm luôn nhánh đọc token từ query trong `OnMessageReceived`, giống trình duyệt.
- `SkipNegotiation` bỏ qua `negotiate`, nên kiểm riêng `POST /hubs/game/negotiate` trả 401: đây là bước trình duyệt gọi trước tiên.
- Đăng ký `On("Error")` trước khi gọi method và chờ bằng `TaskCompletionSource` có timeout; không dùng `Task.Delay` cố định.
- Luôn có test đối chứng: tài khoản bình thường kết nối và gọi `StartGame` thành công. Nếu không, test từ chối có thể xanh chỉ vì cấu hình kết nối sai.

### Mutation
Mỗi mutation: test xanh → áp mutation → test nêu tên phải **đỏ đúng lý do** → khôi phục → test xanh. Ghi kết quả vào `tasks.md`.
- **Cờ/hook `internal`** cho M3, M6 và ca đối chứng của M21 (mẫu `ShopPurchaseSensitivityTests`): `UseRowLocks`, `LockAdminRow`, `LockAffectedUsers`, `BeforeWrite`. Test thường của M4 dùng hook `BeforeCommit`.
- **Sửa code tạm rồi khôi phục** cho các mutation còn lại. Không thêm cờ tắt kiểm tra bảo mật vào code production. Không commit mutation; kiểm `git diff` sạch sau khi khôi phục.

| M | Mutation | Lớp có thể che lỗi | Test phải đỏ |
|---|---|---|---|
| M1 | Bỏ so `TokenVersion` | `LockedAt` vẫn chặn khi còn khóa | `OldToken_AfterLockThenUnlock_Returns401` (khóa rồi **mở khóa**) |
| M2 | Thêm claim role vào JWT và đọc role từ claim | Nếu chỉ đổi chỗ đọc, token không có claim nên admin nào cũng 403 và test thu quyền vẫn xanh | `SameToken_RoleGrantedThenRevokedBySql_Returns200Then403` |
| M3 | Bỏ `FOR UPDATE` | Hai request chạy lệch nhau; CHECK `>= 0` chỉ chặn số âm, không chặn mất cập nhật; khóa `KEY SHARE` của FK không chặn lệnh cập nhật số dư | `AdjustCoins_WithoutRowLocks_LosesUpdate` và `AdjustXp_WithoutRowLocks_LosesUpdate` (barrier ép cả hai cùng đọc trước khi ghi): khi có mutation, bất biến bị phá |
| M4 | Ghi nhật ký bằng context khác, ngoài transaction | Lỗi nghiệp vụ xảy ra trước khi ghi | `Write_FailsBeforeCommit_LeavesNoActionAndNoChange` (hook `BeforeCommit` ném lỗi sau `SaveChanges`) |
| M5 | Bỏ kiểm tự nhắm mình | Giao diện ẩn nút; DB không chặn | `Self_LockCoinsXp_Returns409CannotTargetSelf` qua HTTP, cho cả ba thao tác |
| M6 | Chỉ khóa dòng user đích | Cần đúng thời điểm mới deadlock | `CrossAdmins_TargetOnlyLock_Deadlocks` (barrier sau khi khóa, trước `SaveChanges`) và `AdjustVsMatchSettlement_TargetOnlyLock_Deadlocks`: khi có mutation phải thấy `40P01` |
| M7 | Bỏ bước kiểm RequestId sau khi khóa | Với chỉnh Xu/XP, unique index vẫn trả đúng 409 nếu bước nghiệp vụ đạt | `Lock_SameRequestId_ReturnsDuplicateRequest` (mutation trả `already_locked`), `SameRequestIdDifferentDelta_ReturnsDuplicateAndDoesNotApply` (lần gửi lại trừ quá số dư; mutation trả `insufficient_balance`) và `DeleteRoom_SameRequestId_ReturnsDuplicateRequest` (mutation trả 404) |
| M8 | Bỏ bắt lỗi `23505` | Bước kiểm RequestId sau khi khóa chặn hết khi cùng admin | `DuplicateRequestId_TwoAdminsDifferentTargets_OneSucceedsOne409` (barrier `BeforeWrite`; mutation trả 500) |
| M9 | Kiểm role trong controller thay cho policy | Với ít request, kết quả vẫn là 403 | `NonAdmin_61RequestsInOneMinute_All403No429` |
| M10 | Thiếu claim `tv` thì bỏ qua so version | `LockedAt` vẫn chặn khi còn khóa | `TokenWithoutVersion_AfterLockThenUnlock_Returns401` |
| M11 | Bỏ kiểm `LockedAt` khi xác thực | API khóa cũng tăng version nên token cũ vẫn bị chặn | `LockedAtSetBySqlOnly_Returns401` (chỉ đặt `LockedAt`, giữ nguyên version) |
| M12 | Bỏ `EnsureActiveAsync` ở method host | Long Polling xác thực lại mỗi request; `JoinRoom` cũng có kiểm riêng | `Host_LockedAfterJoin_StartEndNextRejected` qua **WebSocket**, vào phòng **trước** khi khóa, kiểm riêng từng method |
| M13 | Bỏ policy `HubAccess` | `JoinRoom` vẫn từ chối sau khi đã kết nối; nếu gộp một test, lỗi ở `negotiate` làm test dừng trước phần WebSocket | Hai test riêng: `Connect_LockedOrStaleVersion_NegotiateReturns401` và `Connect_LockedOrStaleVersion_WebSocketUpgradeReturns401` (`SkipNegotiation`, 401 ngay lúc upgrade) |
| M14 | Bỏ kiểm khóa ở `SubmitAnswer` | `JoinRoom` chặn nếu vào **sau** khi khóa | `Player_LockedAfterJoin_SubmitRejected_GuestStillAccepted`: vào phòng **trước** khi khóa |
| M15 | Kiểm trạng thái phòng trước khi lấy khóa | Chạy tuần tự thì vẫn đúng | `DeleteRoom_BecomesInProgressWhileWaiting_Returns409`: transaction khác giữ khóa phòng và đổi sang `InProgress`; chờ đến khi lệnh xóa thực sự bị chặn (kiểm bằng `pg_blocking_pids`) rồi mới commit |
| M16 | Bỏ bước kiểm lại dòng admin sau khi khóa | Gửi lần lượt, hoặc gửi đồng thời mà không điều khiển thứ tự: request sau đã bị 401/403 ngay ở xác thực hoặc policy. 403 của policy không có `code` nên test phải kiểm đúng `admin_revoked` | `MutualLock_BothPastAuth_One204One403AdminRevoked`; `UserAction_AdminRevokedWhileWaiting_Returns403AdminRevoked`; `DeleteRoom_AdminRevokedWhileWaiting_Returns403AdminRevoked` (khi có mutation, request thành công) |
| M17 | Bỏ guard `EnsureNotTracked` | Code hiện tại không track `User` trước khi khóa nên luồng thường vẫn đúng | `TrackedAdmin_ThrowsInsteadOfUsingStaleRole`, `TrackedTarget_ThrowsInsteadOfUsingStaleBalance` |
| M18 | Cộng bằng `int` | Với số dư nhỏ thì không tràn; khi tràn, số âm vẫn bị từ chối nhưng sai mã (`insufficient_*`) | `Overflow_Returns409WithoutChange` kiểm đúng `amount_overflow` |
| M19 | Kiểm trần bằng `Math.Abs` | Chỉ `int.MinValue` mới tràn khi đổi dấu | `InvalidDelta_Returns400` có `int.MinValue` |
| M20 | Chốt thưởng khóa `Users` theo `Id` giảm dần | Cần đúng thời điểm mới deadlock | `AdjustVsMatchSettlementContainingAdminAndTarget_NoDeadlockAndKeepsInvariant` |
| M21 | Xóa phòng chỉ khóa dòng admin | Dữ liệu mẫu thiếu `PlayerId` thì không có lần sửa thứ hai; cần đúng thời điểm mới deadlock | `DeleteVsPracticeSubmit_PlayerWithReward`, `DeleteVsSettlementOfAnotherRoomWithSharedPlayers` (`40P01`). Hai test `*_AdminRowOnlyLock_Deadlocks` chứng minh tự động, đủ hai thứ tự |
| M22 | Bỏ người có `PracticeSessions` khỏi danh sách khóa | Người ôn có thưởng vẫn được khóa nhờ `MatchRewards` | `DeleteVsPracticeSubmit_HostWithoutReward` (`23503` → 500) |
| M23 | Luôn gửi sự kiện khi xóa phòng | Người trong phòng `Lobby` vẫn nhận đúng | `DeleteDraftOrFinished_DoesNotBroadcast` (gửi sự kiện mốc, không chờ theo thời gian) |
| M24 | Đọc danh sách khóa trước khi khóa phòng | Danh sách chỉ sai nếu lượt ôn được commit đúng lúc lệnh xóa chờ phòng | `DeleteRoom_SessionCreatedWhileWaitingForRoom_AlsoLocksThatUser` |
| M25 | Mốc ngày tính theo nửa đêm UTC | Trận vào buổi trưa giờ VN thuộc cùng một ngày ở cả hai cách tính | `Stats_FinishedToday_UsesVietnamMidnightBoundaries` |
| M26 | Sai cận: `>=` thành `>` (a), `<` thành `<=` (b) | Chỉ sai với trận kết thúc đúng mốc 17:00 UTC | Như M25, có trận đúng mốc và lệch 1 micro giây |
| M27 | Tính 6 ngày (a) hoặc 8 ngày (b) thay vì 7 | Chỉ sai nếu có trận ở ngày biên | `Stats_Last7Days_IncludesTodayAndPreviousSix` (mỗi ngày một trận, cả ngoài khoảng) |
| M28 | Bỏ lọc `Status = Finished` | Dữ liệu thật: phòng chưa kết thúc có `EndedAt` NULL nên vẫn bị loại | `Stats_OnlyFinishedRoomsCountAsMatches` (cả 4 trạng thái đều có `EndedAt`) |
| M29 | Cộng mọi phạm vi AI | Chỉ có dòng `global` thì vẫn đúng | `Stats_UsersRoomsAiPractice_MatchSeededData` |
| M30 | Bỏ lọc ngày của XP ôn tập | Chỉ có dữ liệu hôm nay thì vẫn đúng | Như M29 |
| M31 | Tráo số phòng `Draft` và `Lobby` | Hai số bằng nhau thì không thấy | `Stats_RoomsByStatus_AllFourPresent` (số lượng khác nhau, có trạng thái 0 phòng) |
| M32 | Endpoint có `[AllowAnonymous]` (a), có `[DisableRateLimiting]` (b), hoặc endpoint thứ 10 (c) | Test 401/403 chỉ kiểm endpoint đã biết, và không kiểm rate limit của từng endpoint | `AdminEndpoints_AllRequireAdminPolicyAndRateLimit` |
| M33 | Client hủy: không bắt lỗi (a), bỏ điều kiện `when` (b), không đặt `Rejected` (c), bắt mọi `Exception` (d) | (a) client đã đi nên chỉ thấy trong log; (c) endpoint cần đăng nhập vẫn trả 401 | (a) `ClientAbortsDuringAccessQuery_IsRejectedWithoutErrorLog`; (b) `AccessCheckCanceledWhileClientConnected_Returns500AndLogsError`; (c) `OnTokenValidated_ClientAborted_RejectsWithoutThrowing`; (d) `OnTokenValidated_DatabaseErrorWhileClientAborted_Throws` |
| M34 | `isAccountRejected` tìm mã ở bất kỳ đâu (a), luôn trả `false` (b) | (a) chuỗi thật luôn có mã ở cuối | `sessionErrors.test.ts`: (a) mã nằm giữa chuỗi; (b) bốn chuỗi thật |
| M35 | `JoinRoom` bị từ chối thành mất kết nối (a), bỏ kiểm `Reconnecting` (b) | (b) client thường tự nối lại sau đó | `FirstJoin_HostRejected…`, `FirstJoin_ConnectionDropsMidCall_StaysReconnecting` |
| M36 | `JoinRoom` sau khi nối lại không có `catch` | `vi.fn()` gắn `.then` vào promise nó trả về, nên test không thấy lỗi chưa xử lý | `JoinAfterReconnect_HostRejected_ChecksAccountWithoutUnhandledRejection` (kết nối giả trả promise riêng) |
| M37 | Người chơi cũng gọi `getMe()` | Chỉ thấy khi đếm số lời gọi | Ba test `*_Player*_NeverChecksAccount` |
| M38 | Bỏ `getMe()` khi `start()` thất bại (a) hoặc khi nối lại thất bại (b) | Hai đường độc lập nhau | `Start_HostFailsTwice…`, `AutoReconnect_Host…` |
| M39 | Dùng `retryReason` thay cho `previousRetryCount > 0` | Sau lần nối lại thất bại thì cả hai cùng đúng | `AutoReconnect_Host_ChecksOnlyAfterAFailedAttempt` (kiểm cả lần đầu) |
| M40 | Bỏ giới hạn một lời gọi mỗi lúc | `getMe()` trả về nhanh thì các lời gọi không chồng nhau | `AccountCheck_OnlyOneAtATime_EvenAfterManualReconnect` |
| M41 | Lỗi nào của `getMe()` cũng xóa phiên | Giả lập `getMe()` thì không thấy phiên thật | `StartFails_*_KeepsSessionAndKeepsRetrying` (chỉ giả lập `fetch` và SignalR) |
| M42 | `LiveLobby` (a), `LiveQuestion` (b), `PlayQuestion` (c) coi bị từ chối là mất kết nối | Ba component tách biệt | `gameActionErrors.test.tsx` |
| M43 | `isRoomDeleted` bỏ kiểm `method` (a) hoặc `code` (b) | | `sessionErrors.test.ts` |
| M44 | `PlayPage` không kèm thông báo (a); chỉ nhận phòng bị xóa khi chưa có `RoomState` (b) | (b) `PlayPage` vẫn về `/join` nhờ `shouldDiscardSession` | `PlayPage.test.tsx`; `RoomLivePage.test.tsx` và `gameScreen.test.ts` |
| M45 | `LoginPage` nhận biết bằng mã 403 | `ACCOUNT_LOCKED` cũng là 403 | `LoginPage_Other403_ShowsServerTitleNotLockedMessage` |
| M46 | `AdminRoute` chỉ chặn khi `role === 'user'` | User thường vẫn bị chặn | `AdminRoute_phiên cũ thiếu role_ShowsNotFound` |
| M47 | Ba lệnh của chủ phòng không gọi `getMe()` | Lỗi vẫn được ném lại và sự kiện `Error` vẫn hiện | Ba test `*_HostRejected_ChecksAccountAndRethrows` |
| M48 | Hiện link khi `role !== 'user'` (a); thiếu link ở menu điện thoại (b) hoặc thanh desktop (c) | (a) User thường vẫn không thấy link | `AppHeader_LegacySessionWithoutRole_HasNoAdminLink`; `AppHeader_Admin_HasAdminLinkInBothMenuAndDesktopBar` |
| M49 | Route `/admin` thiếu `AdminRoute` | Server vẫn trả 403 | `NormalUser_SeesNotFoundAndCallsNoAdminApi`, `RoleIsTakenFromServer_NotFromStoredSession` |
| M50 | Chỉ coi `admin_revoked` là mất quyền (a: 403 của policy không có code); bỏ `batchCalls` (b) | (b) Màn hình vẫn đúng, chỉ có cảnh báo của React | `Forbidden_ShowsMessageKeepsSession_AndRecheckLoadsPageAgain` |
| M51 | Gặp 403 thì xóa phiên | | Như M50 |
| M52 | Tìm mới không về trang 1 | Đang ở trang 1 thì không thấy lỗi | `Search_OnlyOnSubmit_AndGoesBackToFirstPage` |
| M53 | Tên thiếu `.name-truncate` (a); email thiếu `title` (b) | jsdom không tính bố cục | `Users_LongName_*`, và số đo bằng Chrome |
| M54 | `PlayPage` bỏ lý do khi gặp `unauthorized` | `not_found` vẫn có lý do | Ba ca `JoinUnauthorized_GoesToJoinWithServerReason` |
| M55 | Sinh RequestId khi gửi (a); mở lại vẫn dùng mã cũ (b) | Gửi đúng một lần thì không thấy lỗi | `ResendInSameDialog_ReusesRequestId_ReopenUsesNewOne` |
| M56 | Coi `duplicate_request` là lỗi | | `DuplicateRequest_IsReportedAsRecorded_NotFailure` |
| M57 | Ghi xong không tải lại dữ liệu | | `AfterWrite_ReloadsStatsUsersAndLog` |
| M58 | Bỏ `retry: false` (a) hoặc `networkMode: 'always'` (b) | (a) Mặc định của mutation là không thử lại, nên test bật thử lại ở client | `ServerError_IsNotRetriedAutomatically`; `Offline_SendsOnceAndFailsNow_InsteadOfWaitingForNetwork` |
| M59 | Bước một của hộp chỉnh số dư gửi luôn (a); bấm đúp "Tiếp tục" thì gửi (b) | TanStack Query gọi hàm gửi bất đồng bộ: kiểm "chưa gửi" ngay sau cú bấm thì luôn xanh, phải chờ một nhịp | `SecondStep_*`; `DoubleClickOnContinue_*` |
| M60 | Đang gửi: không khóa nút Hủy (a); trình duyệt đóng hộp thì mở khóa các nút (b); sự kiện `close` đến muộn xóa mất kết quả (c) | Dialog giả phải phát `close` sau khi đóng, như Chrome | `Pending_*`; `BrowserClosesDialogWhilePending_*`; `Notice_SurvivesCloseEvent_*` |
| M61 | Chưa rõ kết quả: vẫn cho sửa (a); mở khóa sau khi gửi lại nhận 429 (b) | (b) Phải kiểm nút trước câu chữ | `Uncertain_LocksEditing_*` |
| M62 | Hiện nút khóa và chỉnh số dư ở dòng của chính mình | Server vẫn chặn | `OwnRow_HasNoLockOrAdjustButton` |
| M63 | Nhận số lượng 0 (a), 10001 (b) hoặc số thập phân (c); không trim ghi chú (d); nhận ghi chú 201 ký tự (e) | Server vẫn chặn (a, b, c, e) và tự trim (d) | `adminAdjustment.test.ts` |
| M64 | Hiện nút xóa với phòng đang thi đấu | Server vẫn chặn | `InProgressRoom_HasReasonInsteadOfDeleteButton` |
| M65 | Bấm nút khóa thì gửi luôn | Như M59 | `Lock_AsksFirst_*`, `Cancel_SendsNothing` |
| M66 | Đổi `min-h-[44px]` thành `min-h-11` | jsdom không đo được; `.btn` trên điện thoại vốn cao 44px | `EveryButtonInPage_IsAtLeast44px_ByFixedPixelsNotRem`; Chrome đo được 38,5px ở hai kích thước desktop |

**Cách đếm `40P01`**: `DeadlockCounter` nghe `AppDomain.FirstChanceException`. Câu `SELECT … FOR UPDATE` nhiều dòng khóa dần từng dòng, nên `40P01` có thể nổ lúc đọc kết quả (`NpgsqlDataReader.Read`). `DbCommandInterceptor.CommandFailed` không thấy lỗi này, vì vậy bộ đếm cũ ở đợt 4 có thể báo 0 dù có deadlock. Test đối chứng cố tình tạo deadlock để kiểm chính bộ đếm.

**Cách dựng test M16 qua HTTP, không phụ thuộc may rủi về thời gian**
1. Test mở transaction riêng và khóa các dòng cần thiết: cả hai admin (khóa lẫn nhau) hoặc dòng admin (bị thu quyền).
2. Gửi request. Bước xác thực chỉ `SELECT` thường nên không bị chặn và vẫn thấy quyền cũ; request chỉ dừng ở câu khóa.
3. Chờ tới khi đủ số kết nối đang bị chặn. Kiểm bằng `pg_blocking_pids`, tính cả trường hợp chặn **gián tiếp**: request thứ hai có thể đang chờ request thứ nhất chứ không chờ transaction của test. Chỉ xét đúng DB tạm, có timeout, không dùng `Task.Delay` cố định.
4. Với trường hợp thu quyền, transaction của test đổi `Role` bằng SQL. Sau đó commit và kiểm kết quả.
5. Kiểm mã HTTP, `code`, dữ liệu, số dòng nhật ký và không có `40P01`. Chạy thêm các trường hợp bị đặt `LockedAt` và chỉ đổi `TokenVersion`, vì nếu chỉ thử thu quyền thì bỏ hai điều kiện kia test vẫn xanh.

Test bản **không** mutation của M3/M6 không dùng barrier: khi có khóa, hai transaction không thể cùng tới barrier. Các test này chạy nhiều vòng đồng thời rồi kiểm bất biến và không có lỗi `40P01`. Ở bản mutation (`UseRowLocks = false` hoặc `LockAdminRow = false`), dòng admin vẫn được đọc, chỉ là không khóa. Vì vậy bước kiểm lại vẫn chạy và đạt, không che mất lỗi cần quan sát.

M8 không có tình trạng này: hai admin và hai user đích tách biệt nên cả hai cùng tới được barrier.

## Migration và triển khai production

**Thứ tự bắt buộc: migration trước, deploy backend sau.** Làm ngược lại thì truy vấn kiểm tài khoản và đăng nhập sẽ lỗi vì thiếu cột, và mọi request có JWT hợp lệ trả 500. Backend cũ vẫn chạy được trên schema mới vì các cột mới có giá trị mặc định hoặc cho phép NULL.

1. Xuất SQL, lưu **ngoài repo** như 005:
   `dotnet ef migrations script 20261121094752_AddPracticeMode AddAdmin --idempotent`
   → `D:\IT_Code\Quiz_Battle\sql\006-AddAdmin.sql`; ghi kích thước, SHA-256 và có BOM hay không. Lệnh này **không có** `--connection` và không kết nối DB, nhưng vẫn khởi động host để đọc cấu hình. Vì vậy phải đặt `ConnectionStrings__Default` và `Jwt__Key` giả cho riêng tiến trình đó (như `scripts/migrate-prod.ps1`). `dotnet ef database update` thì luôn phải có `--connection`.
2. Kiểm file: chỉ có **một** `DROP`, là `DROP CONSTRAINT "CK_CoinTransactions_ReasonShape"`. `ADD CONSTRAINT` cùng tên phải là lệnh thay đổi schema kế tiếp và nằm trong cùng cặp `START TRANSACTION`/`COMMIT`. Không có `DELETE FROM` hay `TRUNCATE`. Chữ `ON DELETE` của FK không tính là lệnh xóa.
3. Chạy file **hai lần** trên DB tạm đang ở `AddPracticeMode` và có dữ liệu mẫu, dùng `ON_ERROR_STOP=1`. Cả hai lần phải thoát mã 0, dữ liệu cũ không đổi, CHECK mới chặn dữ liệu sai và RLS đã bật. Dữ liệu mẫu phải có mọi `Reason` mà CHECK cũ cho phép. Chạy thêm một DB đối chứng có dòng `Reason` lạ: `ADD` phải báo `23514` và cả migration được rollback.
4. Người dùng tự chạy `006a-kiem-tra-truoc.sql` (chỉ đọc) trên Supabase. Chỉ được thấy `MatchReward` và/hoặc `ShopPurchase`, nếu khác thì **dừng**. Nếu đạt thì chạy `006-AddAdmin.sql` (Session pooler, cổng 5432), rồi kiểm:
   ```sql
   SELECT "MigrationId" FROM "__EFMigrationsHistory" ORDER BY 1 DESC LIMIT 1;
   SELECT relname, relrowsecurity FROM pg_class WHERE relname IN ('AdminActions', 'XpAdjustments');
   ```
5. Merge và deploy backend, frontend.
6. Người dùng tự cấp admin đầu tiên bằng `006b-cap-admin.sql` (README, mục Quản trị, có cùng câu lệnh). Thay email ở một chỗ rồi chạy cả file. Email được so không phân biệt hoa thường. `UPDATE` và bước kiểm `ROW_COUNT` nằm trong một khối `DO`: khác 1 dòng (0 hoặc nhiều hơn 1) thì báo lỗi và **không thay đổi nào được lưu**, không phụ thuộc người chạy có nhớ `ROLLBACK` hay không. Câu `SELECT` cuối liệt kê mọi admin để xác nhận.
   `Users` không có unique index trên `lower("Email")`. Unique index trên `"Email"` cùng `CK_Users_Email_Lowercase` khiến bình thường không thể có hai dòng khớp.
   Không cần đăng nhập lại, chỉ cần tải lại trang. Thu quyền: dùng câu lệnh trên, đổi `'admin'` trong câu `UPDATE` thành `'user'`.
7. Mở khóa khẩn cấp khi không còn admin nào dùng được (không giảm `TokenVersion`):
   `UPDATE "Users" SET "LockedAt" = NULL WHERE "Email" = lower('EMAIL_CUA_BAN');`
   Cách này không ghi nhật ký, chỉ dùng khi không còn cách nào khác.

Không chỉnh `CoinBalance` hay `TotalXp` bằng SQL vì sẽ phá bất biến.

**Quay lại bản backend cũ**: giữ schema mới, không chạy `Down`. Bản cũ **không** kiểm khóa tài khoản, nên tài khoản đang bị khóa sẽ dùng lại được.
