# Tasks: Trang quản trị

**Input**: [spec.md](./spec.md), [plan.md](./plan.md)

**Tổng: 66 task (T001–T063, thêm T046b, T046c và T061b), 10 đợt**, mỗi đợt khoảng 20 phút. Đợt 1–8 là backend, đợt 9–10 là frontend. Mỗi đợt chỉ xong khi build và test xanh, đã push và CI xanh.

**Quy ước**
- `[P]`: làm song song được (khác file, không phụ thuộc task chưa xong).
- Test DB cần `QUIZBATTLE_TEST_DB`, ghép từ `POSTGRES_*` trong `.env` (cổng 5433, DB `postgres`); không in giá trị ra log.
- **Checkpoint chung**: build Release và toàn bộ test backend xanh, **0 test bị bỏ qua**; đợt có sửa frontend thì chạy thêm `npm run build` và `npm test`. Kiểm exit code **trước** khi push, không pipe lệnh build/test qua `tail`/`head`/`Select-Object`. Push xong chờ CI xanh rồi mới sang đợt sau.
- **Mutation**: xanh → áp mutation → đúng test đỏ, đúng lý do → khôi phục → xanh. Không commit mutation, trừ cờ/hook `internal` của M3, M6, ca đối chứng M21 và `BeforeCommit`. Ghi kết quả ngay dưới task.
- Endpoint mới phải có test 401, 403 và thành công **trong cùng đợt**.

---

## Đợt 1: Schema và bất biến XP ba nguồn

- [x] T001 Domain: thêm `UserRole`, `AdminActionType`, `AdminAction`, `XpAdjustment`; thêm `User.Role/LockedAt/TokenVersion`, `CoinTransaction.AdminActionId`, `CoinTransactionReason.AdminAdjustment`. Sửa chú thích `User.TotalXp` (bỏ "chỉ tăng", nêu ba nguồn), `PracticeAnswer.cs` và `CoinTransaction.cs`. (QĐ1, QĐ2, QĐ3d, QĐ4)
- [x] T002 Cấu hình EF, `DbSet`, converter chữ thường cho `UserRole` và converter cho `AdminActionType` (`lock_user`, …); index, FK, CHECK đúng theo `plan.md`. (QĐ1, QĐ3d, QĐ4, C6, C7, C9)
- [x] T003 Tạo migration `AddAdmin` bằng `dotnet ef`, đọc lại toàn bộ. Sửa thứ tự để `DROP CONSTRAINT "CK_CoinTransactions_ReasonShape"` đứng **ngay trước** lệnh `ADD` cùng tên; thêm hai lệnh bật RLS; không dùng `suppressTransaction`. (QĐ7, C12)
- [x] T004 Test `Integration/AdminSchemaTests.cs`: `NewUser_DefaultsToUserRoleVersionZeroUnlocked`; `Users_InvalidRole_ViolatesCheck`; `CoinTransaction_AdminAdjustment_PositiveAndNegativeAllowed`; `CoinTransaction_AdminAdjustmentWithoutAction_ViolatesCheck`; `CoinTransaction_MatchRewardWithAction_ViolatesCheck`; `AdminAction_WrongShape_ViolatesCheck` (từng loại, gồm thiếu `Note`/`Amount`); `AdminAction_DuplicateRequestId_ViolatesUnique`; `XpAdjustment_ZeroDelta_ViolatesCheck`; `DeleteAdminWithActions_IsRestricted`; `DeleteTargetUser_KeepsAdminAction_CascadesLedgerRows`; `NewTables_HaveRlsEnabled`. (QĐ1, QĐ3d, QĐ4, QĐ7)
- [x] T005 Cập nhật bất biến ở `TestHelpers/XpInvariant.cs` (cộng `XpAdjustments.Delta`), `CLAUDE.md:60` (ba nguồn; thao tác admin khóa cả admin và user đích theo `Id`) và chú thích trong `ProfileRewardsTests.cs`. Tìm toàn repo (trừ `specs/001`–`005`) để không sót mô tả cũ. (QĐ3d)
- [x] T006 Test `XpInvariantTests`: `XpInvariant_ThreeSources_Holds` (delta dương và âm) và `XpInvariant_TotalXpMissingAdjustment_Fails` (chứng minh helper có kiểm nguồn thứ ba). (QĐ3d)
  - Kết quả đợt 1: build Release 0 cảnh báo; 675/675 test xanh, 0 bỏ qua (Postgres thật); `has-pending-model-changes` báo không lệch. SQL idempotent từ `AddPracticeMode`: đúng một `DROP` (`CK_CoinTransactions_ReasonShape`), lệnh schema kế tiếp là `ADD` cùng tên, trong cùng một cặp `START TRANSACTION`/`COMMIT`; RLS bật cho cả hai bảng. Thêm ngoài danh sách T004: chữ thường của role, hình dạng hợp lệ, hành động lạ, `AdminAdjustment` gắn phòng, hai dòng sổ cái cho một nhật ký, xóa nhật ký đã có dòng sổ cái.
- [x] T007 **Checkpoint**: commit `feat: schema quản trị và bất biến XP ba nguồn`, push, CI xanh.
  - CI xanh trên `7555bc5`. Đã áp `AddAdmin` vào DB dev (`localhost:5433/quizbattle`) bằng `--connection` tường minh; lịch sử migration trước kết thúc ở `20261121094752_AddPracticeMode`, sau có `20261130100606_AddAdmin`.

## Đợt 2: TokenVersion và khóa đăng nhập

- [x] T008 `TokenService` thêm claim `tv`; cập nhật `TokenServiceTests` để kiểm `tv` và xác nhận JWT **không có** claim role. (QĐ1, QĐ2)
- [x] T009 Thêm `IAccountAccessService` (`GetAccessAsync`, `EnsureActiveAsync`) dùng **một** hàm so `LockedAt` và version; thêm truy vấn projection theo khóa chính vào `IUserRepository`/`UserRepository`; cập nhật `FakeUserRepository`. (QĐ2, C1)
- [x] T010 `OnTokenValidated` gọi service, đặt role hoặc cờ từ chối vào `HttpContext.Items` qua `AccountAccessItems`; thiếu `tv` = 0, `tv` không phải số nguyên = từ chối; không bắt lỗi DB. (QĐ1, QĐ2, C4)
- [x] T011 Thêm `ForbiddenException` (có `Code`), map sang 403 trong `GlobalExceptionHandler`. `AuthService` kiểm mật khẩu trước, rồi mới trả `ACCOUNT_LOCKED`. Unit test trong `AuthServiceTests`: `Login_LockedCorrectPassword_ThrowsAccountLocked`; `Login_LockedWrongPassword_ThrowsSameUnauthorizedAsBefore`. (QĐ2)
- [x] T012 Test `Http/AccountAccessHttpTests.cs`. Phần khóa dùng SQL vì chưa có API; token không có `tv` do helper trong test tự ký:
  - Version: `OldToken_AfterLockThenUnlock_Returns401`, `NewToken_AfterUnlock_Returns200`, `LockedAtSetBySqlOnly_Returns401`, `TokenVersionChangedOnly_Returns401`.
  - Thiếu hoặc sai claim: `TokenWithoutVersion_ActiveUserVersionZero_Returns200`, `TokenWithoutVersion_LockedUser_Returns401`, `TokenWithoutVersion_AfterLockThenUnlock_Returns401`, `TokenWithInvalidVersion_Returns401`.
  - Khác: `DeletedUserToken_Returns401`; `LoginLocked_CorrectPassword_Returns403AccountLocked`; `LoginLocked_WrongPassword_Returns401WithoutLockInfo`; `CreatePlayer_LockedToken_Returns401TokenInvalidAndCreatesNoPlayer`; `AccessCheckDatabaseError_Returns500Not401` (thay service bằng lớp giả ném lỗi); `AuthenticatedRequest_RunsExactlyOneAccessQueryEachTime` và `AnonymousRequest_RunsNoAccessQuery` (đếm lệnh SQL thật bằng interceptor, chặt hơn đếm số lần gọi service). (QĐ2, C4)
- [x] T013 Chạy mutation **M1, M10, M11**. (QĐ2, C4)
  - Kết quả (mỗi lần chạy 22 test `AccountAccess*`; gốc và sau khi khôi phục đều 22/22 xanh, mã băm file khớp):
    - **M1**: đỏ `OldToken_AfterLockThenUnlock`, `TokenVersionChangedOnly`, `TokenWithoutVersion_AfterLockThenUnlock` và 2 trường hợp unit test.
    - **M10**: chỉ đỏ `TokenWithoutVersion_AfterLockThenUnlock`. `TokenWithoutVersion_LockedUser` vẫn xanh vì bị `LockedAt` che, đúng như dự đoán.
    - **M11**: đỏ `LockedAtSetBySqlOnly` và 1 trường hợp unit test.
- [x] T014 **Checkpoint**: commit `feat: khóa tài khoản có hiệu lực ngay bằng TokenVersion`, push, CI xanh.
  - CI xanh trên `5f0fa2a`; 700/700 test xanh, 0 bỏ qua (chạy trên máy).

## Đợt 3: Policy admin, rate limit và nhật ký chỉ đọc

- [x] T015 Thêm policy `Admin` đọc role từ `HttpContext.Items`. `AdminController` gắn policy và rate limit ở cấp lớp, không kiểm role trong controller/service. Giữ `UseAuthorization` trước `UseRateLimiter`. (QĐ1, QĐ5)
- [x] T016 Thêm rate limit `admin` (60/phút theo `sub`) và mã `ADMIN_RATE_LIMIT` trong `RateLimitRejection`; cập nhật test của `RateLimitRejection` nếu đã có. (QĐ5, C10)
- [x] T017 Thêm `IAdminService`, `IAdminRepository`, `PagedResult<T>` và `GET /api/admin/actions` (projection kèm tên admin, `AsNoTracking`, mới nhất trước). (QĐ4, QĐ5)
- [x] T018 Thêm `role` vào `UserDto` cho đăng nhập, đăng ký và `/me`. Role lấy từ DB tại thời điểm trả về, không lấy từ token: đăng nhập/đăng ký đọc lại bằng `GetAccessAsync` ngay trước khi trả, `/me` đọc user từ DB ngay trước khi trả. (QĐ6, C11)
- [x] T019 Thêm `ApiFactory.CreateAdminClientAsync` và test `Http/AdminAccessHttpTests.cs`: `Actions_Anonymous401_User403_Admin200`; `SameToken_RoleGrantedThenRevokedBySql_Returns200Then403`; `TokenIssuedToAdmin_RoleRevokedBySql_Returns403`; `LockedAdmin_Returns401`; `NonAdmin_61RequestsInOneMinute_All403No429` (nối tiếp nhanh) và `NonAdmin_61ConcurrentRequests_All403No429`, không dùng `Task.Delay` và có kiểm tổng thời gian dưới 1 phút; `Admin_61stRequest_Returns429AdminRateLimit_AndEachAdminHasOwnWindow`; `Actions_InvalidPage_Returns400InvalidPage` (gồm giá trị làm tràn `int`); `Actions_AreNewestFirstAndPaged`; `LoginRegisterMe_ReturnRoleFromDatabase`; `Login_RoleChangedWhileVerifyingPassword_ReturnsCurrentRole`. (QĐ1, QĐ4, QĐ5, QĐ6)
- [x] T020 Chạy mutation **M2** (thêm claim role **và** đọc từ claim) và **M9**. (QĐ1, QĐ5)
  - Kết quả (mỗi lần chạy 11 test `AdminAccess*`; gốc và sau khi khôi phục đều 11/11 xanh, mã băm file khớp):
    - **M2**: đỏ `SameToken_RoleGranted…` (dừng ở bước cấp quyền: cần 200, nhận 403) và `TokenIssuedToAdmin_RoleRevoked…` (cần 403, nhận 200). Chỉ test thứ hai chứng minh được phần thu quyền.
    - **M9a** (kiểm role trong controller): cả hai test 61 request đỏ, đều là 60 lần 403 và 1 lần 429.
    - **M9b** (thêm; rate limiter chạy trước authorization): hai test trên đỏ như M9a; ẩn danh và admin bị khóa nhận 500 thay vì 401.
    - **Role cũ** (thêm; không đọc lại trước khi trả về): chỉ đỏ `Login_RoleChangedWhileVerifyingPassword…`.
- [x] T021 **Checkpoint**: commit `feat: policy quản trị đọc quyền từ database và API nhật ký`, push, CI xanh.
  - CI xanh trên `1107687`; 712/712 test xanh, 0 bỏ qua (chạy trên máy).

## Đợt 4: Danh sách user, khóa và mở khóa

Tách hai lần push: **4a** (T022 và phần Danh sách của T025), **4b** (phần còn lại).

**Quy tắc test đồng thời (4b)**: không dùng `Task.Delay` để chờ, chỉ đồng bộ bằng barrier/hook hoặc `pg_blocking_pids`. Mỗi test đồng thời chạy ít nhất 20 vòng ở bản không mutation; báo số vòng và số lần `40P01` (phải bằng 0).

- [x] T022 `GET /api/admin/users`: `ILIKE` có escape, phân trang, thứ tự ổn định; DTO không có `PasswordHash`/`TokenVersion`. (QĐ3b, QĐ5)
- [x] T023 Khung transaction cho thao tác lên user trong `AdminRepository`: khóa cả hai dòng theo `Id` → **kiểm lại dòng admin** (`Role`, `LockedAt`, `TokenVersion = tv`; không đạt → 403 `admin_revoked`) → kiểm RequestId → 404 → nghiệp vụ → ghi dữ liệu và nhật ký → commit; bắt lỗi `IX_AdminActions_RequestId`. Thêm cờ/hook `internal`: `UseRowLocks`, `LockAdminRow`, `BeforeWrite`, `BeforeCommit`. (QĐ1, QĐ3d, QĐ4, C9, Đ1)
- [x] T024 Endpoint khóa/mở khóa và kiểm đầu vào: `invalid_request_id`, `cannot_target_self`, `already_locked`, `not_locked`. (QĐ2, QĐ3b, C8)
- [x] T025 Test `Http/AdminUsersHttpTests.cs` (danh sách) và `Http/AdminLockHttpTests.cs` (khóa/mở khóa và các test mất quyền qua HTTP của T026):
  - Danh sách: `Users_Anonymous401_User403_Admin200`; `Users_SearchEmailOrName_IsCaseInsensitive`; `Users_SearchWildcards_AreLiteral`; `Users_Pagination_IsStable`; `Users_InvalidSearchOrPage_Returns400WithCode`; `Users_Response_HasExpectedFieldsAndNoSecrets`.
    - **Xong ở 4a** (`1a1436d`, CI xanh): 6 test; toàn bộ 718/718 xanh, 0 bỏ qua. Thêm ngoài spec: từ khóa có ký tự NUL (`%00`) trả 400 `invalid_search`, vì Postgres không nhận ký tự này.
  - Khóa/mở khóa: `LockUnlock_Anonymous401_User403_Admin204`; `Lock_OldTokenRejectedOnNextRequest`; `Unlock_KeepsVersion_OldTokenStillRejected`; `Lock_AnotherAdmin_Succeeds`; `Lock_Self_Returns409CannotTargetSelf`; `Lock_AlreadyLockedOrUnlock_NotLocked_Returns409WithoutActionOrVersionChange`; `LockUnlock_UnknownUser_Returns404`; `LockUnlock_MissingOrEmptyRequestId_Returns400`; `LockUnlock_Success_WritesOneAction`. (QĐ2, QĐ3b, QĐ4, QĐ5, C8)
- [x] T026 Test `Integration/AdminUserTransactionTests.cs`: `Write_FailsBeforeCommit_LeavesNoActionAndNoChange`; `Lock_SameRequestId_ReturnsDuplicateRequest` (tuần tự) và `Lock_SameRequestIdConcurrently_OneAppliedOneDuplicateRequest` (đồng thời): một dòng nhật ký, version tăng đúng một lần; `DuplicateRequestId_TwoAdminsDifferentTargets_OneSucceedsOne409` (bên thua không đổi dữ liệu); `FailedRequest_DoesNotConsumeRequestId`; `CrossAdmins_ManyRounds_NoDeadlock` (gọi repository trực tiếp, không qua xác thực; mỗi vòng đặt lại trạng thái, đúng một bên thành công, bên kia `admin_revoked`); `CrossAdmins_TargetOnlyLock_Deadlocks`.
  - Kiểm lại quyền, qua HTTP và dựng theo `plan.md` (M16): `MutualLock_BothPastAuth_One204One403AdminRevoked` (đúng một bên bị khóa, một dòng nhật ký, không có `40P01`); `UserAction_AdminRevokedWhileWaiting_Returns403AdminRevoked` (ba trường hợp: thu quyền, đặt `LockedAt`, chỉ đổi version; không đổi dữ liệu, không có nhật ký); thêm `UserAction_AdminRevokedWhileWaitingOnTargetRow_Returns403AdminRevoked`: request chờ ở dòng **đích** với snapshot cũ, quyền bị thu ở dòng admin, câu khóa vẫn phải đọc bản mới nhất. (QĐ1, QĐ4, C9, Đ1)
  - Số vòng và số lần `40P01` ở bản không mutation (**đính chính ở đợt 6**: bộ đếm ban đầu chỉ bắt lỗi lúc gửi lệnh SQL nên có thể bỏ sót `40P01` xảy ra lúc đọc dòng, và số 0 báo khi đó chưa đủ tin cậy. Bảng này là số **đo lại** bằng `DeadlockCounter` mới, vẫn là 0; không dùng `Task.Delay`):

    | Test | Số vòng | `40P01` |
    |---|---|---|
    | `Lock_SameRequestIdConcurrently…` | 20 | 0 |
    | `DuplicateRequestId_TwoAdminsDifferentTargets…` | 20 | 0 |
    | `CrossAdmins_ManyRounds_NoDeadlock` | 50 | 0 |
    | `MutualLock_BothPastAuth…` | 20 | 0 |
    | `UserAction_AdminRevokedWhileWaiting…` | 60 (3 cách mất quyền × 20) | 0 |
    | `UserAction_AdminRevokedWhileWaitingOnTargetRow…` | 60 (3 × 20) | 0 |

    Đối chứng: `CrossAdmins_TargetOnlyLock_Deadlocks` cố tình tạo deadlock trong 1 vòng và đếm được đúng 1 lỗi `40P01`.
- [x] T027 Chạy mutation **M16** (bỏ cả bước, rồi bỏ lần lượt từng điều kiện), **M4**, **M6**, **M7** (phần khóa user), **M8** và **M5** (phần khóa user). (QĐ2, QĐ4, C9)
  - Kết quả (mỗi lần chạy 19 test; gốc và sau khi khôi phục đều 19/19 xanh, mã băm file khớp):
    - **M16a** (bỏ cả bước): đỏ `MutualLock` (cả hai 204), `CrossAdmins_ManyRounds` (cả hai thành công) và hai test `UserAction_AdminRevoked…` (204 thay vì 403).
    - **M16b/c/d** (bỏ riêng `Role`/`LockedAt`/`TokenVersion`): hai test `UserAction_AdminRevoked…` đỏ, đúng ở trường hợp của điều kiện bị bỏ. `MutualLock` **vẫn xanh** vì khóa đổi cả `LockedAt` lẫn version, nên hai điều kiện che nhau (và `Role` không đổi).
    - **M4a** (nhật ký commit trước, ở transaction riêng): `Write_FailsBeforeCommit` còn 1 dòng nhật ký. Bốn test khác cũng đỏ vì mutation nhả khóa sớm. Lần chạy đầu M4a không chạy do lỗi script; đã sửa và chạy lại.
    - **M4b** (nhật ký ghi sau khi đã commit thay đổi): `DuplicateRequestId_TwoAdmins` thấy tài khoản của bên thua vẫn bị khóa. `Write_FailsBeforeCommit` chỉ đỏ ở bước kiểm "đã ghi nhật ký trước khi lỗi"; riêng phần kiểm sau rollback không bắt được.
    - **M5** (khóa): chỉ đỏ `Lock_Self` (204 thay vì 409). Phần Xu/XP chạy ở đợt 6.
    - **M6** (mặc định chỉ khóa dòng đích): `CrossAdmins_ManyRounds` và `MutualLock` báo `40P01` ngay vòng 1; `UserAction_AdminRevokedWhileWaiting` đỏ vì đọc dòng admin không khóa nên thấy quyền cũ. Đã thêm bước kiểm `40P01` trước khi kiểm kết quả mỗi vòng, vì lần chạy đầu chỉ báo sai loại lỗi.
    - **M7** (khóa): hai test `Lock_SameRequestId…` nhận `already_locked` thay vì `duplicate_request`. Phần xóa phòng chạy ở đợt 7.
    - **M8**: chỉ đỏ `DuplicateRequestId_TwoAdmins` (`DbUpdateException` thay vì 409).
- [x] T028 **Checkpoint**: commit `feat: quản trị tài khoản và khóa, mở khóa có nhật ký`, push, CI xanh.
  - CI xanh trên `027ffa0`; 737/737 test xanh, 0 bỏ qua (chạy trên máy).

## Đợt 5: Chặn tài khoản bị khóa trong SignalR

- [x] T029 Thêm `Microsoft.AspNetCore.SignalR.Client` **8.0.34** chỉ vào `QuizBattle.Tests.csproj`; ghi vào dòng Test trong `CLAUDE.md`. Thêm helper kết nối **WebSocket** qua TestServer, có `access_token` trong query. (C5)
- [x] T030 Gắn policy `HubAccess` vào `MapHub`, chỉ chặn khi có cờ từ chối trong `Items`; không yêu cầu đăng nhập. (QĐ2, C5, Đ2)
- [x] T031 Hub gọi `EnsureActiveAsync` ở `JoinRoom` (host), `StartGame`, `EndQuestion`, `NextQuestion`; đọc `tv` bằng cùng hàm với REST. Lỗi phân biệt được: `AccountRejectedException` → filter gửi `Error/unauthorized` rồi ném `HubException("ACCOUNT_REJECTED")`; ghi quy ước vào `CLAUDE.md`. (QĐ2, C1, Đ2)
- [x] T032 `JoinAsPlayerAsync` kiểm `snapshot.Users`. `SubmitAnswerSnapshot` thêm `IsAccountLocked`, chỉ truy vấn khi có `UserId`; cập nhật `FakeGameRepository`. Unit test trong `GameServiceTests`: `SubmitAnswer_LockedAccount_ThrowsAccountRejected`; `JoinAsPlayer_LockedAccount_ThrowsAccountRejected`; test tích hợp `SubmitAnswerSnapshot_OnlyAccountPlayersQueryUsers` (khách: 0 truy vấn `Users`, người có tài khoản: đúng 1). (QĐ2, C2)
- [x] T033 Test `Http/GameHubAccountTests.cs` (lớp hỗ trợ `HubTestClient.cs` ép `WebSockets` + `SkipNegotiation`; mọi lần bị từ chối đều so khớp **toàn bộ** chuỗi `HubException` và cả sự kiện `Error`):
  - Kết nối: `Connect_ActiveHost_CanJoinAndStart` (đối chứng); `Connect_LockedOrStaleVersion_NegotiateReturns401` và `Connect_LockedOrStaleVersion_WebSocketUpgradeReturns401` (tách từ một test ở đợt 6; mỗi test thử đủ bốn cách: khóa như API, chỉ `LockedAt`, chỉ `TokenVersion`, tài khoản đã xóa); `Connect_Anonymous_Accepted`; `Connect_ExpiredToken_KeepsCurrentBehavior` (kết nối được, `JoinRoom` báo `unauthorized`).
  - Chủ phòng: `Host_LockedAfterConnect_JoinRoomRejected`; `Host_LockedAfterJoin_StartEndNextRejected` (mỗi method một trường hợp, phòng ở đúng trạng thái để method đó đáng lẽ thành công; trạng thái phòng không đổi); `Host_LockedThenUnlocked_OldConnectionStillRejected`; `Host_LockedMidMatch_TimerStillAdvancesQuestionsAndFinishesMatch` (chốt hành vi: timer thật vẫn tự chuyển câu và kết thúc trận).
  - Người chơi: `Player_LockedAfterJoin_SubmitRejected_GuestStillAccepted` (không tạo dòng `Answers` cho người bị khóa); `Player_Locked_RejoinRejected`; `Player_Unlocked_SessionWorksAgain`. (QĐ2, C1, C2, C5)
- [x] T034 Test `LockedPlayer_MatchFinishes_StillReceivesRewardAndInvariantHolds` trong `RewardSettlementTests.cs`, khóa hành vi đã ghi ở Hạn chế. (C2)
- [x] T035 Chạy mutation **M12** (lần lượt từng method), **M13**, **M14**. (QĐ2, C1, C2, C5)
  - Kết quả (mỗi lần chạy 15 test; gốc và sau khi khôi phục đều 15/15 xanh, mã băm file khớp):
    - **M12** theo từng method, lần nào test của method đó cũng đỏ vì không có `HubException`: `JoinRoom` → `Host_LockedAfterConnect` (`Connect_ExpiredToken` cũng đỏ, là tác dụng phụ của mutation); `StartGame` → `Host_LockedAfterJoin` và `Host_LockedThenUnlocked`; `EndQuestion` → `Host_LockedAfterJoin` và `Host_LockedMidMatch`; `NextQuestion` → chỉ `Host_LockedAfterJoin`.
    - **M13**: chỉ đỏ `Connect_LockedOrStaleVersion`, dừng ở bước `negotiate` (không trả 401) nên lần chạy này chưa tới phần kiểm `StartAsync`. **Chạy lại ở đợt 6** sau khi tách test: đỏ cả hai, `negotiate` không trả 401 và `StartAsync` qua WebSocket (`SkipNegotiation`) kết nối được.
    - **M14** (`SubmitAnswer`): đỏ `Player_LockedAfterJoin` và 1 unit test.
    - **M14b** (thêm; người chơi `JoinRoom`): đỏ `Player_Locked_RejoinRejected` và 1 unit test.
    - **Không ném `HubException`** (thêm): đỏ 7 test, gồm mọi test hub kiểm việc bị từ chối sau khi đã kết nối.
- [x] T036 **Checkpoint**: commit `feat: chặn tài khoản bị khóa trong SignalR`, push, CI xanh.
  - CI xanh trên `1c75fcb`; 753/753 test xanh, 0 bỏ qua (chạy trên máy).

## Đợt 6: Chỉnh Xu và XP

- [x] T037 Service và endpoint chỉnh Xu/XP dùng khung T023: kiểm `delta`, ghi chú, tự nhắm mình, số âm và `amount_overflow`; tạo `CoinTransaction` hoặc `XpAdjustment` gắn `AdminActionId`. Làm cùng việc treo về `User` đã được track (mục "Việc treo"). (QĐ3d, QĐ4, C7)
- [x] T038 Test `Http/AdminAdjustmentHttpTests.cs`: `CoinsAndXp_Anonymous401_User403_Admin200`; `Self_LockCoinsXp_Returns409CannotTargetSelf`; `InvalidDelta_Returns400` (thiếu, 0, ±10001, `int.MaxValue`, `int.MinValue`, `int.MinValue + 1`); `BoundaryDelta_PlusMinus10000_Accepted`; `InvalidNote_Returns400` (thiếu, 2 hoặc 201 ký tự, toàn khoảng trắng, có ký tự NUL); `BoundaryNote_3And200_AcceptedAndTrimmed`; `MissingOrEmptyRequestId_Returns400`; `UnknownUser_Returns404`; `CoinsBelowZero_Returns409WithoutChangeOrAction`; `XpBelowZero_Returns409WithoutChangeOrAction`; `AdjustToExactlyZero_Succeeds`; `Overflow_Returns409WithoutChange` (cả trường hợp chạm đúng `int.MaxValue` thì thành công); `Success_WritesOneLedgerRowLinkedToOneAction`; `XpDecrease_LowersLevel_AndZeroXpLeavesLeaderboard`. (QĐ3d, QĐ4, QĐ5, C7)
- [x] T039 Test `Integration/AdminAdjustmentTransactionTests.cs`. Sau **mỗi vòng**, kiểm cả bất biến Xu và bất biến XP ba nguồn bằng `XpInvariant`:
  - Hai request: `TwoCoinDebits_OnlyOneFits_OneSucceedsOne409`; `TwoXpDebits_OnlyOneFits_OneSucceedsOne409`; `TwoCredits_NoLostUpdate` (Xu và XP).
  - Gửi trùng: `SameRequestId_Concurrent_OneAppliedOneDuplicateRequest` (Xu và XP); `SameRequestIdDifferentDelta_ReturnsDuplicateAndDoesNotApply`.
  - Với luồng khác: `AdjustVsShopPurchase_KeepsInvariant`; `AdjustVsPracticeSubmit_KeepsInvariant`; `AdjustVsMatchSettlementContainingAdminAndTarget_NoDeadlockAndKeepsInvariant` (cặp nguy hiểm nhất). (QĐ3d, C9)
  - Guard `User` đã track: `TrackedAdmin_ThrowsInsteadOfUsingStaleRole`; `TrackedTarget_ThrowsInsteadOfUsingStaleBalance`; `TrackedUnrelatedUser_IsAllowed`.
  - Số vòng và số lần `40P01` ở bản không mutation (không dùng `Task.Delay`):

    | Test | Số vòng | `40P01` |
    |---|---|---|
    | `TwoCoinDebits…` | 20 | 0 |
    | `TwoXpDebits…` | 20 | 0 |
    | `TwoCredits_NoLostUpdate` | 60 (3 cặp loại × 20) | 0 |
    | `TwoAdminsAdjustEachOther_BothSucceed` | 20 | 0 |
    | `SameRequestId_Concurrent…` | 40 (Xu, XP × 20) | 0 |
    | `AdjustVsShopPurchase…` | 20 | 0 |
    | `AdjustVsPracticeSubmit…` | 20 | 0 |
    | `AdjustVsMatchSettlementContainingAdminAndTarget…` | 40 (đủ 2 thứ tự `Id` × Xu/XP × 2 cách giữ khóa) | 0 |

    Đối chứng: `AdjustVsMatchSettlement_TargetOnlyLock_Deadlocks` cố tình tạo deadlock trong 1 vòng và đếm được đúng 1 lỗi `40P01`. Chính test này làm lộ lỗi của bộ đếm cũ; chi tiết ở `plan.md`, mục Mutation.
- [x] T040 Test độ nhạy cho **M3** (chung file với T039): `AdjustCoins_WithoutRowLocks_LosesUpdate` và `AdjustXp_WithoutRowLocks_LosesUpdate`. Chạy **M5** cho Xu và XP. Chạy lại **M4** với cả hai loại chỉnh số dư. Thêm `Write_FailsBeforeCommit_LeavesNoActionLedgerOrChange`; chạy thêm M6, M7, M13 và M17–M20. (QĐ3d, QĐ4)
  - Kết quả (mỗi lần chạy 42 test; gốc và sau khi khôi phục đều 42/42 xanh, mã băm file khớp). Lần đầu M4b không chạy do lỗi script (đoạn thay thế chứa lại dòng cần tìm); đã đổi thứ tự sửa và chạy lại riêng M4b.
    - **M3**: 7 test đỏ. `TwoCredits` và `AdjustVsPracticeSubmit` lệch bất biến; hai test `Two…Debits` và `AdjustVsShopPurchase` có cả hai bên cùng thành công; chốt thưởng báo `40P01` ở vòng 6. Test đối chứng chốt thưởng đỏ là tác dụng phụ (không còn khóa nên không tạo được deadlock). Hai test `*_WithoutRowLocks_LosesUpdate` tự tắt khóa nên vẫn xanh; chúng xác nhận số dư thấp hơn tổng sổ cái (30).
    - **M4a** (nhật ký commit trước): `Write_FailsBeforeCommit` còn 1 dòng nhật ký, là lý do cần thấy. Bảy test khác đỏ vì mutation nhả khóa sớm rồi ghi lại giá trị cũ.
    - **M4b** (nhật ký ghi sau khi commit): 22 test đỏ vì dòng sổ cái vi phạm FK `AdminActionId` (`23503`) hoặc do hệ quả của lỗi đó. **FK che lỗi này**: dữ liệu không thể commit khi chưa có nhật ký, nên mutation không chứng minh được bằng số dòng nhật ký.
    - **M5** (Xu/XP): chỉ đỏ `Self_LockCoinsXp` (200 thay vì 409).
    - **M6**: `TwoAdminsAdjustEachOther` và cặp chốt thưởng báo `40P01` ngay vòng 1.
    - **M7**: chỉ đỏ `SameRequestIdDifferentDelta` (`insufficient_balance` thay vì `duplicate_request`). `SameRequestId_Concurrent` vẫn xanh vì unique index che.
    - **M13**: xem T035.
    - **M17** (bỏ guard): đỏ `TrackedAdmin` và `TrackedTarget` (không ném lỗi).
    - **M18** (cộng bằng `int`): chỉ đỏ `Overflow` (`insufficient_balance` thay vì `amount_overflow`).
    - **M19** (`Math.Abs`): chỉ đỏ `InvalidDelta` (`int.MinValue` trả 500).
    - **M20** (chốt thưởng khóa ngược `Id`): cặp chốt thưởng báo `40P01` ở vòng 2. Test đối chứng đỏ là tác dụng phụ (kịch bản deadlock của nó dựa vào thứ tự `Id` tăng dần).
  - Trên code cuối: backend 784/784, frontend 471/471, 0 bỏ qua (chạy trên máy).
- [x] T041 **Checkpoint**: commit `feat: chỉnh Xu và XP có nhật ký, chống gửi trùng`, push, CI xanh.
  - CI #125 xanh trên `7397f5f` (người dùng xác nhận); 784/784 test xanh, 0 bỏ qua (chạy trên máy).

## Đợt 7: Tra cứu và xóa phòng

**Thay đổi thiết kế trước khi code**: phép thử trên Postgres cho thấy cách khóa ban đầu (chỉ khóa dòng admin) gây deadlock với nộp ôn tập và với chốt thưởng phòng khác. Đã chốt **phương án B**: khóa trước mọi tài khoản liên quan. Nguyên nhân và phân tích từng cặp ở `plan.md`, mục Xóa phòng.

- [x] T042 `GET /api/admin/rooms/{code}`: chuẩn hóa mã sang chữ hoa, dùng projection, không trả câu hỏi hay đáp án. (QĐ3c, C3)
- [x] T043 `DELETE /api/admin/rooms/{code}?requestId=`: khóa `Room` → đọc danh sách tài khoản liên quan → khóa chúng bằng một câu `ORDER BY "Id" FOR SHARE` và **kiểm lại** dòng admin như T023 → kiểm RequestId → 404 → kiểm trạng thái → xóa và ghi nhật ký → commit. Phần khóa là hàm dùng chung `LockRoomForDeletionAsync` (`RoomDeletionLock.cs`). Giữ nguyên luồng xóa của chủ phòng. (QĐ1, QĐ3c, QĐ4, C9, Đ1, Đ3)
- [x] T044 `GameBroadcaster.RoomDeletedAsync`: chỉ gửi sau khi commit và khi trạng thái trước khi xóa là `Lobby`; dùng `Error` có sẵn; lỗi gửi chỉ ghi log. Unit test trong `GameBroadcasterTests`: `RoomDeleted_SendsJoinRoomNotFoundToRoomGroup`; `RoomDeleted_SendFails_DoesNotThrow`. (QĐ3c)
- [x] T045 Test `Http/AdminRoomsHttpTests.cs`: `LookupAndDelete_Anonymous401_User403_AdminSuccess`; `Lookup_UnknownRoom_Returns404`; `Lookup_LowercaseCode_Works`; `Delete_DraftLobbyFinished_Returns204AndWritesAction`; `Delete_InProgress_Returns409RoomLiveWithoutAction`; `Delete_UnknownRoom_Returns404`; `DeleteRoom_SameRequestId_ReturnsDuplicateRequest` (tuần tự) và `DeleteRoom_SameRequestIdConcurrently_OneAppliedOneDuplicateRequest` (đồng thời); `Delete_MissingOrEmptyRequestId_Returns400`; `DeleteLobby_ConnectedHostAndPlayer_ReceiveJoinRoomNotFound` (WebSocket thật); `DeleteDraftOrFinished_DoesNotBroadcast`; `DeleteFailed_DoesNotBroadcast` (bị từ chối, và lỗi ngay trước khi commit). Các test "không gửi" gửi thêm một sự kiện mốc rồi kiểm không có `Error` đến trước, không chờ theo thời gian. (QĐ3c, QĐ4, QĐ5)
- [x] T046 Test `Integration/AdminRoomDeletionTests.cs`: `DeleteFinishedRoom_WithRewardsAndPractice_KeepsInvariants` (kiểm `XpInvariant` trước và sau; đủ dòng `MatchRewards`, `CoinTransactions`, `PracticeSessions`, `PracticeAnswers`; các FK thành NULL; nhật ký còn mã phòng); `DeleteRoom_BecomesInProgressWhileWaiting_Returns409`; `DeleteRoom_FailsBeforeCommit_KeepsRoomAndNoAction`; `DeleteRoom_AdminRevokedWhileWaiting_Returns403AdminRevoked` (ba trường hợp như T026, thử cả khi đang chờ khóa `Room` và khi đang chờ dòng admin; phòng còn nguyên, không có nhật ký, không gửi sự kiện). Thêm `DeleteRoom_SessionCreatedWhileWaitingForRoom_AlsoLocksThatUser`: danh sách khóa phải đọc sau khi khóa phòng. Dữ liệu mẫu (`MatchTestData.cs`) đi qua chốt thưởng **thật** để `MatchRewards` có `PlayerId`. (QĐ1, QĐ3c, QĐ4, Đ1)
- [x] T046b Test đồng thời `Integration/AdminRoomDeletionConcurrencyTests.cs` (Postgres thật, qua HTTP; chốt thưởng gọi `GameService` thật) và test catalog `Integration/AdminRoomDeletionForeignKeyTests.cs`. Mỗi ca 40 vòng, chia đều hai thứ tự. Thứ tự bị ép bằng cách giữ một dòng rồi chờ `pg_blocking_pids`, không dùng `Task.Delay`. Mỗi vòng kiểm `40P01`, mã trả về, dữ liệu, rồi bất biến XP ba nguồn và Xu. Chỉ API admin và nộp ôn tập phải có `code`: lỗi 404/409 của luồng chủ phòng xóa và vào phòng vốn không có `code`. (QĐ3c, QĐ3d)

    | Test | Xóa trước | Xóa sau | Số vòng | `40P01` |
    |---|---|---|---|---|
    | `DeleteVsPracticeSubmit_PlayerWithReward` | xóa 204, nộp 404 `not_found` | nộp 200, xóa 204 | 40 | 0 |
    | `DeleteVsPracticeSubmit_HostWithoutReward` | xóa 204, nộp 404 `not_found` | nộp 200, xóa 204 | 40 | 0 |
    | `DeleteVsSettlementOfAnotherRoomWithSharedPlayers` (admin có và không là người chơi) | cả hai thành công | cả hai thành công | 40 | 0 |
    | `DeleteVsJoinLobby` (người vào là admin hoặc người khác) | xóa 204, vào 404 | vào 201, xóa 204 | 40 | 0 |
    | `DeleteVsHostDeletesSameRoom` | admin 204, chủ phòng 404 | chủ phòng 204, admin 404 `room_not_found` | 40 | 0 |
    | `DeleteRoom_AdminRevokedWhileWaiting…` (T046) | | | 120 (3 cách mất quyền × 2 chỗ chờ × 20) | 0 |
    | `DeleteRoom_SameRequestIdConcurrently…` (T045) | | | 20 | 0 |

    Đối chứng (chỉ khóa dòng admin, M21): `DeleteVsPracticeSubmit_AdminRowOnlyLock_Deadlocks` và `DeleteVsSettlement_AdminRowOnlyLock_Deadlocks` chạy mỗi thứ tự 1 vòng, và **cả 4 vòng đều đếm được đúng 1** lỗi `40P01`. Với ôn tập, bên nộp nhận 500 ở cả hai thứ tự. Với chốt thưởng, xóa trước thì chốt thưởng bị hủy, xóa sau thì lệnh xóa nhận 500 (bên nào bị hủy là do Postgres chọn, test chỉ yêu cầu đúng một bên). Sau mỗi vòng, bất biến vẫn đúng.

    Test catalog: `ForeignKeysTouchedByRoomDeletion_MatchReviewedList`; `OnlyMatchRewardsIsUpdatedTwice_AndItsOnlyOtherForeignKeyIsUsers`; `NewForeignKeyToRoom_IsDetected` (thêm một FK trong transaction rồi rollback để chứng minh câu đọc catalog phát hiện được). Rộng hơn yêu cầu: kiểm cả FK trỏ tới `Answers` và mọi kiểu `ON DELETE`, vì FK `RESTRICT` mới sẽ làm xóa phòng báo lỗi.
- [x] T046c Chốt hành vi ôn tập sau khi admin xóa phòng (`Http/PracticeHttpTests.cs`), không sửa code ôn tập và không trường hợp nào ra 500:
  - `Submit_AfterAdminDeletedRoom_Returns404ForCurrentAndAlreadyAnsweredQuestion`: câu hiện tại và câu **đã chấm** đều nhận 404 `not_found`; đáp án cũ và XP còn nguyên, `QuestionId` là NULL.
  - `GetSession_AfterAdminDeletedRoom_IsCompletedWithZeroQuestionsButKeepsSummary`: 200, lượt được đóng, `total = 0`, `answeredCount = 0`, `current` và `lastResult` là null; `summary` vẫn có `correctCount = 1` và 5 XP. Gọi lần hai ra kết quả như cũ.
- [x] T047 Chạy mutation **M7** và **M16** (phần xóa phòng), **M15** và **M4** (phần xóa phòng); thêm **M21–M24**. (QĐ3c, QĐ4, C9)
  - Kết quả: M16b/c/d chạy 29 test (xóa phòng và khóa user), các mutation khác chạy 32 test của đợt 7. Bản gốc 32/32 xanh. Sau mỗi lần, đúng file bị sửa được khôi phục và mã băm SHA-256 của cả ba file đều khớp.
    - **M4a** (nhật ký commit trước): `DeleteRoom_FailsBeforeCommit` còn 1 dòng nhật ký, là lý do cần thấy. Năm test đồng thời khác cũng đỏ vì mutation nhả khóa sớm.
    - **M4b** (nhật ký ghi sau khi đã commit lệnh xóa): `DeleteRoom_FailsBeforeCommit` và `DeleteFailed_DoesNotBroadcast` thấy phòng đã mất. `DeleteRoom_SameRequestIdConcurrently` nhận 404 thay vì 409.
    - **M7**: đỏ hai test `DeleteRoom_SameRequestId…` (404 thay vì 409).
    - **M15**: chỉ đỏ `DeleteRoom_BecomesInProgressWhileWaiting` (204 thay vì 409).
    - **M16a** (bỏ cả bước): chỉ đỏ `DeleteRoom_AdminRevokedWhileWaiting` (204 thay vì 403).
    - **M16b/c/d** (bỏ riêng `Role`/`LockedAt`/`TokenVersion`): đỏ test trên, đúng ở trường hợp của điều kiện bị bỏ. Hai test `UserAction_AdminRevoked…` của đợt 4 cũng đỏ vì dùng chung hàm.
    - **M21** (mặc định chỉ khóa dòng admin): cặp ôn tập của người có thưởng và cặp chốt thưởng báo `40P01` ngay vòng 1. `HostWithoutReward` đỏ vì 500, và test danh sách khóa cũng đỏ.
    - **M22** (bỏ `PracticeSessions`): `HostWithoutReward` nhận 500, log xác nhận `23503` tại `FK_PracticeAnswers_Questions_QuestionId`. Test danh sách khóa cũng đỏ. `PlayerWithReward` **vẫn xanh** vì `MatchRewards` che.
    - **M23** (luôn gửi sự kiện): chỉ đỏ `DeleteDraftOrFinished_DoesNotBroadcast`.
    - **M24** (đọc danh sách trước khi khóa phòng): chỉ đỏ `DeleteRoom_SessionCreatedWhileWaitingForRoom`. Các test đồng thời khác **vẫn xanh** vì dữ liệu của chúng có sẵn từ trước khi xóa.
  - Trên code cuối: backend 815/815, frontend 471/471, 0 bỏ qua (chạy trên máy).
- [x] T048 **Checkpoint**: commit `feat: quản trị viên tra cứu và xóa phòng`, push, CI xanh.
  - CI #126 xanh trên `edcc812` (người dùng xác nhận); 815/815 test xanh, 0 bỏ qua (chạy trên máy).

## Đợt 8: Thống kê và SQL production

- [x] T049 `GET /api/admin/stats`: số trận tính theo `VietnamDay` với cận đổi sang UTC; luôn trả đủ 4 trạng thái phòng. (QĐ3a, Đ4)
- [x] T050 Test `Integration/AdminStatsTests.cs` và `Http/AdminStatsHttpTests.cs`. `Stats_RoomsByStatus_AllFourPresent` xóa `Rooms` trong một transaction rồi rollback để thử trạng thái có 0 phòng. Cách này an toàn vì cả 39 file có test cần DB (tính đến trước đợt 8) và các file mới đều thuộc collection `Database`, chạy tuần tự, và mỗi lần chạy có DB tạm riêng. DB test dùng chung, nên so **chênh lệch trước/sau** hoặc dùng `FakeTimeProvider` với ngày riêng cho mỗi test: `Stats_FinishedToday_UsesVietnamMidnightBoundaries` (ngay trước, đúng và ngay sau mốc 17:00 UTC); `Stats_Last7Days_IncludesTodayAndPreviousSix`; `Stats_OnlyFinishedRoomsCountAsMatches`; `Stats_RoomsByStatus_AllFourPresent`; `Stats_UsersRoomsAiPractice_MatchSeededData` (AI chỉ tính `global`, XP chỉ tính hôm nay); `Stats_NoCountersForDay_ReturnsZero`. Test HTTP: `Stats_Anonymous401_User403_Admin200`; `Paging_NonNumericOrBeyondInt_Returns400WithoutCode` (`page=abc` và `page` vượt `int`, cho cả `users` và `actions`: lỗi 400 mặc định của ASP.NET, không có `code`) để chốt hành vi. (QĐ3a, QĐ5)
- [x] T051 Test rà soát `AdminEndpoints_AllRequireAdminPolicyAndRateLimit` (`Http/AdminStatsHttpTests.cs`): đọc `EndpointDataSource`, nên endpoint ở controller khác cũng không lọt. Danh sách phải khớp đúng 9 cặp method + route trong `plan.md`, gồm cả `GET` và `DELETE rooms/{code}`. Endpoint nào cũng có policy `Admin` và rate limit `admin`, không có `[AllowAnonymous]` hay `[DisableRateLimiting]`. (QĐ5)
- [x] T052 Xuất `D:\IT_Code\Quiz_Battle\sql\006-AddAdmin.sql` (ngoài repo) bằng lệnh trong `plan.md`. Kiểm `DROP`, `DELETE`, `TRUNCATE`, vị trí `ADD CONSTRAINT`, cặp transaction và RLS; ghi kích thước và SHA-256. (QĐ7, C12)
  - Kết quả: 6584 byte, **có BOM UTF-8**, xuống dòng CRLF. SHA-256 `f9f0b9bf3f4ec0a7b3e64a24dd52aff44cfeaad8655e92570a0883b909892b85`. File chỉ chứa `AddAdmin`, nằm trọn trong một cặp `START TRANSACTION`/`COMMIT`, và bật RLS cho hai bảng mới. Có đúng một `DROP` (`CK_CoinTransactions_ReasonShape`, dòng 129), lệnh schema kế tiếp là `ADD` cùng tên (dòng 136). Không có `DELETE FROM` hay `TRUNCATE`. `migrations script` không có `--connection`, nên lệnh chạy với chuỗi kết nối và khóa JWT giả.
  - Hai file kèm theo, UTF-8 không BOM: `006a-kiem-tra-truoc.sql` (chỉ đọc) và `006b-cap-admin.sql` (cấp admin, tự kiểm đúng 1 dòng).
- [x] T053 Chạy file SQL **hai lần** trên DB tạm ở `AddPracticeMode` có dữ liệu mẫu, rồi xóa **đúng** DB tạm đó. Ghi kết quả: mã thoát, dữ liệu trước/sau, lịch sử migration, CHECK, RLS. Không chạm DB dev hay production. (QĐ7)
  - Chạy đúng file của T052 (so lại SHA-256 trước khi chạy), dùng `psql` có `ON_ERROR_STOP=1` và `dotnet ef` có `--connection`. Dữ liệu mẫu có đủ hai Reason mà CHECK cũ cho phép, kể cả dòng có `RoomId`/`MatchRewardId` NULL. `AdminAdjustment` chỉ thêm được sau lần 1.
  - **DB A**: file (a) trước lần 1 ra `MatchReward` 4, `ShopPurchase` 1. Cả hai lần chạy đều thoát mã 0. Sau mỗi lần, các mục sau đều đạt:
    - lịch sử migration, RLS và giá trị mặc định của ba cột mới;
    - bất biến Xu và XP ba nguồn;
    - CHECK mới đã được xác thực và chặn 4/4 dữ liệu sai bằng `23514`.
  - Sau lần 1, số dòng và md5 của cột cũ ở 11 bảng không đổi. Trước lần 2 có đủ 3 Reason (`AdminAdjustment` gồm cả cộng và trừ). Sau lần 2, `Users`, `CoinTransactions`, hai bảng mới, lịch sử và OID của CHECK đều không đổi (không `DROP`/`ADD` lại), và admin vẫn là admin.
  - **File (b) trên DB A**: chưa thay email, email sai, hoặc có 2 dòng khớp thì thoát mã 3 và không cấp quyền cho ai. Email đúng, hoặc viết hoa khác bản lưu và có khoảng trắng hai đầu, thì cấp đúng 1 admin. `Users` không có unique index trên `lower("Email")`, mà có unique index trên `"Email"` và `CK_Users_Email_Lowercase`.
  - **DB B (đối chứng)**: một dòng có Reason `Legacy`, CHECK cũ ở dạng `NOT VALID`. File 006 dừng ở `ADD` với `23514` và thoát mã 3. Mọi thứ được rollback: không có cột, bảng hay dòng lịch sử mới, CHECK cũ vẫn còn, dữ liệu không đổi. File (a) cũng làm lộ dòng `Legacy`.
  - Đã xóa đúng hai DB tạm, còn sót 0.
- [x] Mutation đợt 8: **M25–M33**.
  - Kết quả: M25–M32 chạy 9 test thống kê, M33 chạy 27 test kiểm tài khoản. Bản gốc của cả hai nhóm xanh 36/36. Sau mỗi lần, đúng file bị sửa được khôi phục và mã băm của cả bốn file đều khớp.
    - **M25**: đỏ test nửa đêm VN, và cả `Last7Days`.
    - **M26a**: chỉ đỏ test nửa đêm VN. **M26b**: đỏ thêm `Last7Days`.
    - **M27a/b**: chỉ đỏ `Last7Days` (6 và 10 thay vì 8).
    - **M28**: chỉ đỏ `OnlyFinished` (4 thay vì 1).
    - **M29**: chỉ đỏ `MatchSeededData` (10 thay vì 7). **M30**: đỏ test đó (85 thay vì 35) và `NoCountersForDay`.
    - **M31**: chỉ đỏ `RoomsByStatus`. `MatchSeededData` **vẫn xanh** vì test đó thêm số phòng `Draft` và `Lobby` bằng nhau.
    - **M32a/b/c**: đỏ test rà soát, nêu đúng lý do. M32a còn làm đỏ test 401/403: ẩn danh nhận 500 vì bộ chia rate limit cần user đã đăng nhập.
    - **M33a**: lần đầu, test tích hợp dừng ở bước kiểm mã 401 nên **chưa chứng minh được** phần log. Đã kiểm log trước rồi chạy lại: đỏ vì có đúng dòng Error của `JwtBearerHandler`, kèm mã 499. Unit test cũng đỏ.
    - **M33b**: đỏ unit test và test HTTP (401 thay vì 500). **M33c**: chỉ đỏ unit test, vì endpoint cần đăng nhập vẫn trả 401. **M33d**: chỉ đỏ unit test về DB lỗi.
  - Trên code cuối: backend 829/829, frontend 471/471, 0 bỏ qua (chạy trên máy).
- [x] T054 Cập nhật `README.md`: tính năng, thứ tự migration rồi deploy, SQL cấp/thu quyền, hạn chế chính. **Checkpoint**: commit `feat: thống kê quản trị và hướng dẫn triển khai`, push, CI xanh. (QĐ3a, QĐ7)
  - CI #127 xanh trên `035b014` (người dùng xác nhận); 829/829 test xanh, 0 bỏ qua (chạy trên máy). Chưa chạy SQL production và chưa merge. Thứ tự đã chốt: đợt 9 → đợt 10 → người dùng chạy SQL production → merge.

## Đợt 9: Frontend cho phiên đăng nhập và phòng

**Chứng minh chuỗi lỗi trước khi code**: `@microsoft/signalr` 10.0.11 thật (Node 24) nối tới backend thật trên DB dev, với một tài khoản thử mới bị khóa bằng SQL. `JoinRoom`, `StartGame`, `EndQuestion` và `NextQuestion` của chủ phòng đều ra đúng chuỗi ghi trong `plan.md`. `/api/auth/me` trả 401, đăng nhập lại trả 403 `ACCOUNT_LOCKED`. Đã xóa phòng và tài khoản thử (phòng trước, user sau); `SELECT` lại ra 0 dòng cho cả hai. Không cần sửa backend hay migration.

- [x] T055 Thêm `role` vào `AuthUser`, sửa dữ liệu mẫu trong test. Thêm `AdminRoute` (đợt 10 mới dùng). Link trong `AppHeader` (điện thoại và desktop) **dời sang T060**, thêm cùng lúc với route `/admin`, để không có code thừa. (QĐ6, C11)
- [x] T056 `LoginPage` hiện thông báo riêng cho `ACCOUNT_LOCKED`. Khi host kết nối thất bại, gọi `getMe()` như `plan.md` mô tả; không gọi với người chơi dùng `sessionToken`. Nhận biết `invoke` bị từ chối bằng đuôi `HubException: ACCOUNT_REJECTED` (hàm thuần, có test), và sửa các chỗ đang coi mọi lỗi `invoke` là "Mất kết nối", gồm cả `JoinRoom` sau khi tự kết nối lại chưa có `catch`. Phần kiểm tài khoản tách ra hook `useHostAccountCheck` (mỗi lúc một lời gọi). Sửa thêm một lỗi có sẵn: rớt mạng giữa lần `JoinRoom` đầu không còn báo mất kết nối khi client vẫn đang tự nối lại. (QĐ2, Đ2)
- [x] T057 Khi phòng bị xóa, PlayPage chuyển về `/join` kèm thông báo; RoomLivePage hiện thông báo và link về `/dashboard`, kể cả khi đã có `RoomState`. Phần nhận biết lỗi là hàm thuần trong `sessionErrors.ts`. Mã phòng sai hoặc phòng của người khác cũng ra `JoinRoom/not_found`, nên `RoomLivePage` hiện cùng màn này, không còn nút "Thử lại". (QĐ3c)
- [x] T058 Test Vitest: `sessionErrors.test.ts` (chỉ `JoinRoom/not_found` được coi là phòng bị xóa); `LoginPage` với `ACCOUNT_LOCKED`; `PlayPage` và `RoomLivePage` khi phòng bị xóa; `GameConnectionProvider`: host lỗi kết nối → gọi `getMe()`, 401 → phiên bị xóa, lỗi mạng → vẫn thử lại, người chơi → không gọi `getMe()`; `AdminRoute` với user thường, admin và phiên cũ thiếu `role`. (QĐ2, QĐ3c, QĐ6)
  - Test dùng kết nối SignalR giả (`realtime/fakeHubConnection.ts`). Riêng `hostAccountSession.test.tsx` dùng `AuthProvider`, `ProtectedRoute` và API client thật, chỉ giả lập `fetch` và SignalR, để kiểm phiên thật sự bị xóa hoặc được giữ. `gameActionErrors.test.tsx` kiểm cả ba màn gọi `invoke`. Một ca của `gameScreen.test.ts` (`not_found` → `joinError`) đổi thành `roomDeleted` theo T057.
  - Mutation **M34–M47** (mỗi lần chạy 148 test): mutation nào cũng đỏ ở test mong đợi. Sau mỗi lần, đúng file bị sửa được khôi phục và mã băm của cả 10 file đều khớp.
    - **M36**: lần đầu test chỉ đỏ ở bước kiểm `getMe()`, **chưa chứng minh được** phần promise không ai xử lý. Lý do: `vi.fn()` tự gắn `.then` vào promise nó trả về, nên Node coi promise đã được xử lý. Đã cho kết nối giả trả promise riêng, kiểm phần này trước và chạy lại bản gốc (148/148 xanh). Lần hai test đỏ đúng chỗ, và Vitest cũng báo "Unhandled Rejection". M34, M35, M38, M39, M43, M44b và M47 đã chạy **trước** khi sửa kết nối giả; đầu đợt 10 đã chạy lại với kết nối giả mới. 11 lần chạy (M34a/b, M35a/b, M38a/b, M39, M43a/b, M44b, M47; mỗi lần 148 test) cho **cùng số test đỏ và cùng lý do** như trước. Vậy kết nối giả cũ chỉ che phần promise không ai xử lý của M36.
    - Các mutation làm đỏ nhiều test: **M34b** (14), **M43b** (9), **M43a** (5), **M38a** (4), **M44b** (4).
  - Skill giao diện: `lint.mjs` 0 FAIL, 0 WARN. `inspect.mjs` chạy trên `/login` của bản build: 0 FAIL, 1 WARN (hai thẻ cao lệch nhau; đợt này không sửa bố cục trang đó). Chưa chạy `inspect.mjs` cho màn phòng bị xóa vì cần backend và phòng thật.
  - Trên code cuối: frontend 530/530 (471 test cũ: 470 giữ nguyên, 1 ca đổi theo T057; thêm 60), backend 829/829, 0 bỏ qua (chạy trên máy).
- [x] T059 **Checkpoint**: commit `feat: giao diện xử lý tài khoản bị khóa và phòng bị xóa`, push, CI xanh (#128 trên `6d8f8ff`).

## Đợt 10: Trang `/admin`

Nếu quá 20 phút, tách thành hai lần push: **10a** (T060 và phần đọc của T061), **10b** (phần còn lại).

- [x] T060 Thêm API client, kiểu dữ liệu và hook TanStack Query (`retry: false` cho mutation, làm mới danh sách liên quan và nhật ký sau khi ghi). Thêm trang `/admin`, đăng ký route (`ProtectedRoute` bọc `AdminRoute`) và **thêm link** trong `AppHeader`, chỉ hiện với admin, ở cả menu điện thoại và thanh desktop. (QĐ6)
- [x] T061 Làm bốn phần: thống kê; danh sách/tìm user; tra cứu và xóa phòng; nhật ký. Phần nào cũng đủ ba trạng thái tải/lỗi/rỗng; gặp 403 thì báo mất quyền. Khóa, mở khóa, xóa phòng và chỉnh Xu/XP đều có bước xác nhận; ẩn nút khóa và chỉnh số dư ở dòng của chính mình. RequestId sinh khi mở hộp thoại; `duplicate_request` báo là đã ghi nhận. Dùng token có sẵn, mỗi component không quá ~150 dòng. (QĐ3, QĐ6, C9)
  - Phần xem (10a) đã xong: bốn phần của trang, tìm, phân trang, tra cứu phòng và báo mất quyền. Báo mất quyền suy ra từ cache của TanStack Query và không đăng xuất. Phần ghi làm ở 10b.
  - Mutation **M48–M54** (mỗi lần chạy 53 test): mutation nào cũng đỏ đúng test, đúng lý do; sau mỗi lần, mã băm của cả 9 file đều khớp. Riêng **M50b** (báo mất quyền làm React cảnh báo khi bấm "Kiểm tra lại") lần đầu **vẫn xanh** vì bước kiểm `console.error` đặt nhầm test. Đã chuyển sang đúng test; bản gốc xanh 53/53 và chạy lại M50b thì đỏ.
- [x] T061b `PlayPage` luôn kèm lý do của server khi đưa người chơi về `/join`. Tài khoản bị khóa, phiên sai và sai phòng dùng chung mã `unauthorized`, chỉ khác câu thông báo. Test `JoinUnauthorized_GoesToJoinWithoutNotice` đổi thành 3 ca `JoinUnauthorized_GoesToJoinWithServerReason` (M54). (QĐ2)
- [x] T062 Test Vitest:
  - `adminAdjustment.test.ts`: kiểm `delta` và ghi chú ở các giá trị biên.
  - `AdminPage` và các phần con: tải, lỗi, rỗng, có dữ liệu, 403; link chỉ hiện với admin ở cả điện thoại và desktop.
  - Hộp thoại: chưa xác nhận thì không gọi API; nút bị khóa khi đang gửi; gửi lại khi hộp thoại còn mở dùng **cùng** RequestId; đóng rồi mở lại dùng RequestId **mới**; `duplicate_request` báo đã ghi nhận và tải lại dữ liệu; lỗi 409 khác được hiển thị; mutation không tự gửi lại. (QĐ6, C9)
  - Mutation **M55–M66** (22 thay đổi, mỗi lần chạy 86 test): cuối cùng mutation nào cũng đỏ đúng test, đúng lý do; sau mỗi lần, mã băm của cả 15 file đều khớp. Có bốn chỗ phải làm lại:
    - **M59b** lần đầu **vẫn xanh**: TanStack Query gọi hàm gửi trễ một nhịp, nên kiểm "chưa gửi" ngay sau cú bấm thì luôn đúng. Đã cho mọi bước kiểm này chờ một nhịp (`expectNotSent`), bản gốc xanh 86/86 và M59b đỏ.
    - **M59a** và **M65** cũng bị ảnh hưởng: lần đầu không đỏ ở bước "chưa gửi" như thiết kế. Chạy lại thì đỏ đúng bước đó.
    - **M61b** lần đầu đỏ ở câu thông báo, chưa tới bước kiểm nút bị khóa. Đã kiểm nút trước và chạy lại.
    - **M66** lần đầu sửa nhầm, làm mất dấu cách giữa hai class nên đo ra 36px. Sửa đúng thì Chrome đo ra 38,5px.
- [x] T063 Kiểm tay ở 375px và desktop, gồm cả dùng bàn phím. Chạy `lint.mjs` và `inspect.mjs` của skill giao diện nếu có trên máy và sửa hết FAIL; nếu không chạy được thì báo rõ. **Checkpoint cuối**: rà bảng đối chiếu, commit `feat: trang quản trị`, push, CI xanh. **Không merge** cho tới khi người dùng xác nhận đã chạy migration production. (QĐ6, QĐ7) CI xanh: #129 (`d9ca6e6`, 10a) và #130 (`4dfc1c6`, 10b). Kết quả:
  - Đo bản build bằng Chrome, với API giả, ở 320×640, 375×812, 1280×800 và 1536×695, mỗi kích thước 8 trạng thái: không tràn ngang, nút thấp nhất **44px** (`getBoundingClientRect`), hộp thoại nằm trong màn hình hoặc cuộn được tới nút cuối. Tên 50 ký tự (có dấu cách và liền khối) luôn nằm trong thẻ, trên một dòng. Thanh đầu trang đo riêng: 44px trên điện thoại, 36px trên desktop.
  - Đo thêm thanh đầu trang từ 641 đến 1024px. Link mới làm trang tràn 13px ở 641px, nên dưới 900px khoảng cách giữa các link của admin giảm còn 12px. Ở 768px trở xuống, chữ trong link bị xuống dòng với **mọi** tài khoản (có sẵn từ trước, chưa sửa).
  - Bàn phím và chuột: Tab đúng thứ tự, Esc đóng hộp và trả tiêu điểm về nút đã mở (cả sau khi khóa xong), Esc lần đầu không đóng hộp đang gửi, bấm đúp "Tiếp tục" không gửi.
  - Skill giao diện: `lint.mjs --app` (13 file) và `inspect.mjs --app` đều 0 FAIL, 0 WARN.

### Kết quả test trình duyệt 01/12

Cố vấn test `/admin` trên `4dfc1c6`, với backend thật và DB dev. Kết quả: **đạt**. Frontend gọi API qua proxy cùng origin của Vite, nên lần test này không kiểm tra CORS.

- Khóa chủ phòng: chủ phòng bị đưa về `/login`, trận không bắt đầu.
- Đăng nhập khi tài khoản bị khóa: báo đúng lý do.
- Khóa và mở khóa trên giao diện đều được; sau khi mở khóa, token cũ vẫn nhận 401.
- Chỉnh Xu/XP:
  - Bấm đúp "Xác nhận" khi cộng 100 Xu: chỉ có 1 dòng nhật ký `adjust_coins` +100, số dư 0 → 100.
  - Trừ 50 XP khi người dùng đang có 0 XP (`insufficient_xp`): hộp thoại báo "Người dùng không đủ XP để trừ.", XP giữ 0, không có dòng nhật ký mới.
  - Lỗi mạng: gửi lại dùng cùng `requestId`.
  - Mất phản hồi: gửi lại nhận `duplicate_request`, giao diện báo "đã ghi nhận".
- Xóa phòng: người chơi được đưa về `/join` kèm lý do.
- Ở 320px, trang không tràn ngang.

Ba lỗi nhỏ để sau (chưa sửa):

- Lỗi kiểm tra dữ liệu nhập không tự xóa khi gõ tiếp.
- Nút "Quay lại sửa" khi bị tắt khó nhận ra.
- Nhật ký hiện id rút gọn thay vì tên.

---

## Việc treo

- [x] **Đã làm ở đợt 6, chọn guard** (`EnsureNotTracked`, test ở T039, mutation M17): `ExecuteOnUserAsync` dùng `FromSql ... FOR UPDATE` trên `DbContext` có tracking. Nếu `User` liên quan đã được track trước đó trong cùng request, EF giữ giá trị của bản **cũ** dù câu SQL đọc bản mới, nên bước kiểm `admin_revoked` (và cả số dư) có thể sai. Đợt 6 chọn một trong hai:
  - Thêm guard: trước khi khóa, ném lỗi nếu `ChangeTracker` đã có `User` với Id của admin hoặc của người bị tác động; kèm test.
  - Hoặc chứng minh không đường nào track `User` trước khi khóa.
- [x] **Đã làm ở đợt 8**: `OnTokenValidated` truyền `HttpContext.RequestAborted` vào `GetAccessAsync`. Ghi chú cũ đoán rằng client hủy request sẽ bị `GlobalExceptionHandler` ghi log như lỗi 500. Tái hiện 3/3 lần (TestServer, truy vấn Npgsql thật) cho thấy **không phải vậy**: ASP.NET Core 8 trả 499 và handler đó không được gọi, nhưng `JwtBearerHandler` ghi một dòng Error. Đã sửa trong `AccountAccessItems`: chỉ bắt lỗi hủy khi chính client đã hủy, rồi từ chối request (xem `plan.md`, mục Xác thực và quyền). Test: `AccountAccessItemsTests` (3) và `AccountAccessCancellationTests` (2); mutation M33.

## Việc sau Admin

- [x] **Ưu tiên số 1 sau khi merge: sửa luồng chủ phòng xóa phòng** (`RoomRepository.DeleteDeletableAsync`). Luồng này có thể gây `40P01` (chồng với nộp ôn tập, hoặc với chốt thưởng của phòng khác có chung người chơi) và `23503` → 500 cho người ôn không có thưởng. Cách sửa: mở transaction, gọi `LockRoomForDeletionAsync` với `actorUserId` là chủ phòng, kiểm quyền sở hữu và trạng thái **sau khi** khóa, rồi mới xóa. Giữ nguyên mã 404/409. Test: dùng lại các kịch bản của T046b cho luồng chủ phòng, gồm cả ca đối chứng.
  - **Đã làm** (nhánh `fix/host-room-delete-lock`). Repository trả `RoomDeletionResult` (Deleted/NotFound/NotDeletable), service đổi thành 404/409, không còn bước xóa rồi đọc lại. Phòng của người khác được coi như không có ngay sau khi khóa phòng (`requiredHostUserId`), nên không khóa `Users` của người khác. Test: `HostRoomDeletionConcurrencyTests` (ôn tập có thưởng, chủ phòng tự ôn không thưởng, chốt thưởng phòng khác, xóa Draft × mở phòng; mỗi ca 40 vòng, 0 lần `40P01`; hai ca đối chứng `LockAffectedUsers = false` đếm đúng 1 lần mỗi thứ tự), `HostRoomDeletionTests` (404/409/204, kiểm trạng thái sau khi chờ khóa, không chờ khóa `Users` khi không phải chủ phòng). Ca chủ phòng × admin xóa cùng phòng là `DeleteVsHostDeletesSameRoom` có sẵn.
- [ ] Các hạn chế khác quanh việc xóa phòng (bắt đầu lượt ôn, nộp lại câu đã chấm, số liệu tổng kết, `SingleAsync` khi nộp đáp án trận) đã ghi trong `spec.md`, mục Hạn chế đã biết. Chưa lên lịch sửa.

## Phụ thuộc

`Đợt 1 → 2 → 3 → 4 → 5 → 6 → 7 → 8 → 9 → 10`

- Đợt 6 dùng khung transaction ở T023. Đợt 7 dùng helper WebSocket ở T029.
- Thứ tự trên là cố định để mỗi lần push đều dễ kiểm. `[P]` hiện không dùng cho task nào vì các task trong cùng đợt phụ thuộc nhau.
- Đ1–Đ4 đã chốt, không còn điểm nào chờ duyệt.

## Đối chiếu quyết định → task và test

| Quyết định | Nội dung | Task | Test |
|---|---|---|---|
| **1** | Cột `Role`, mặc định và CHECK | T001–T003 | T004 `NewUser_DefaultsTo…`, `Users_InvalidRole…` |
| **1** | Chỉ cấp quyền bằng SQL, không có API | T015, T054 | T051 (danh sách endpoint cố định) |
| **1** | Role đọc từ DB, không từ claim; thu quyền có hiệu lực ngay | T009, T010, T015 | T008 (JWT không có role), T019 `SameToken_RoleGrantedThenRevoked…`, M2 |
| **1** | Kiểm lại quyền sau khi có khóa, chống chạy đua (Đ1) | T023, T043 | T026 `MutualLock…`, `UserAction_AdminRevoked…`; T046 `DeleteRoom_AdminRevoked…`; M16 |
| **2** | `LockedAt`, `TokenVersion` và claim `tv` | T001–T003, T008 | T004, T008 |
| **2** | Một truy vấn mỗi request; khóa hoặc lệch version → 401 | T009, T010 | T012, M1, M10, M11 |
| **2** | Khóa tăng version; mở khóa không giảm | T024 | T025 `Lock_OldToken…`, `Unlock_KeepsVersion…` |
| **2** | Đăng nhập khi bị khóa → 403 `ACCOUNT_LOCKED` | T011, T056 | T011, T012, T058 |
| **2** | SignalR: chủ phòng bị khóa | T030, T031 | T033, M12, M13 |
| **2** | SignalR: người chơi có tài khoản bị khóa | T032 | T032, T033, T034, M14 |
| **2** | Không khóa chính mình; khóa được admin khác | T024 | T025, M5 |
| **3a** | Thống kê theo ngày VN | T049 | T050 |
| **3b** | Tìm, phân trang, khóa/mở khóa user | T022–T024 | T025, T026 |
| **3c** | Chỉ xóa phòng khác `InProgress` (`room_live`) | T042, T043 | T045, T046, M15 |
| **3c** | FK `SET NULL`, giữ bất biến XP/Xu | T043 | T046 `DeleteFinishedRoom…KeepsInvariants` |
| **3c** | Xóa phòng không deadlock, không 500 khi chồng với luồng khác; danh sách khóa theo kịp FK mới | T043, T046b | T046 `DeleteRoom_SessionCreatedWhileWaitingForRoom…`; T046b (5 ca, 2 ca đối chứng, 3 test catalog); M21, M22, M24 |
| **3c** | Hành vi ôn tập sau khi phòng bị xóa | T046c | T046c `Submit_AfterAdminDeletedRoom…`, `GetSession_AfterAdminDeletedRoom…` |
| **3c** | Báo người trong phòng `Lobby` bằng sự kiện có sẵn, không báo khi xóa `Draft`/`Finished` | T044, T057 | T044, T045 `DeleteLobby_Connected…`, `DeleteDraftOrFinished…`, `DeleteFailed…`, T058, M23 |
| **3d** | Ghi chú 3–200, `delta` khác 0 và ≤ 10000, không tự chỉnh mình | T037 | T038, M5 |
| **3d** | Xu: `AdminAdjustment`, CHECK mới, âm → `insufficient_balance` | T001–T003, T037 | T004, T038, T039 |
| **3d** | XP: `XpAdjustments`, âm → 409 | T001–T003, T037 | T004, T038, T039 |
| **3d** | Bất biến XP ba nguồn, sửa `CLAUDE.md`, chú thích và helper | T001, T005 | T006 và mọi test gọi `XpInvariant` |
| **3d** | Cấp độ và bảng xếp hạng khi XP giảm | T037 | T038 `XpDecrease_LowersLevel…` |
| **3d** | Khóa `Users` theo `Id` | T023, T037 | T026 `CrossAdmins…`, T039, T040, M3, M6 |
| **4** | Bảng nhật ký, đích không FK, `AdminUserId` RESTRICT | T001–T003 | T004 `DeleteAdmin…`, `DeleteTargetUser…` |
| **4** | Ghi cùng transaction | T023, T043 | T026, T046, M4 |
| **4** | API nhật ký chỉ đọc | T017 | T019 |
| **5** | 401/403/200 cho từng endpoint | T015 | T019, T025, T038, T045, T050, T051 |
| **5** | Policy chạy trước rate limit; rate limit riêng | T015, T016 | T019 (hai test 61 request), T051, M9 |
| **5** | Lỗi 400/409 có `code` | T017, T022, T024, T037, T043 | T019, T025, T038, T045 |
| **6** | `role` trong `UserDto`; link và trang chỉ cho admin | T018, T055, T060 | T019, T058, T062 |
| **6** | Xác nhận trước thao tác ghi; đúng hệ thiết kế | T061, T063 | T062, T063 |
| **7** | Một migration, RLS cho bảng mới | T003 | T004 `NewTables_HaveRlsEnabled` |
| **7** | SQL idempotent, đúng một `DROP` | T003, T052 | T052, T053 |
| **7** | SQL cấp admin đầu tiên | T052 (`006b-cap-admin.sql`), T054 (README, `plan.md` mục Migration) | T019 (cấp/thu quyền bằng SQL), T053 (chạy thử file (b)) |

### Điểm chốt ở vòng duyệt

| # | Task | Test |
|---|---|---|
| C1 | T009, T031 | T033, M12 |
| C2 | T032 | T032–T034, M14 |
| C3 | T042 | T045 |
| C4 | T010 | T012 (ba test `TokenWithoutVersion_*`), M10 |
| C5 | T029, T030 | T033, M12, M13 |
| C6 | T002, T003 | T004 |
| C7 | T002, T037 | T004, T038 |
| C8 | T024 | T025 |
| C9 | T002, T023, T043, T061 | T004, T026, T039, T045, T062, M7, M8 |
| C10 | T016 | T019 |
| C11 | T018, T055 | T019, T058 |
| C12 | T003 | T004, T052, T053 |
| Đ1 | T023, T043 | T026, T046, M16 |
| Đ2 | T030, T056 | T033, T058, M13 |
| Đ3 | T043 | T045 |
| Đ4 | T049 | T050 `Stats_Last7Days…` |

### Mutation

| M | Nội dung | Chạy ở | Test phải đỏ |
|---|---|---|---|
| M1 | Bỏ so `TokenVersion` | T013 | T012 `OldToken_AfterLockThenUnlock_Returns401` |
| M2 | Đọc role từ claim | T020 | T019 `SameToken_RoleGrantedThenRevokedBySql_Returns200Then403` |
| M3 | Bỏ `FOR UPDATE` | T040 | T039 `TwoCredits_NoLostUpdate` khi ép bằng barrier; hai test `*_WithoutRowLocks_LosesUpdate` ở T040 chứng minh điều này tự động |
| M4 | Ghi nhật ký ngoài transaction | T027, T040, T047 | T026 `Write_FailsBeforeCommit…`, T046 `DeleteRoom_FailsBeforeCommit…` |
| M5 | Bỏ kiểm tự nhắm mình | T027, T040 | T025 `Lock_Self…`, T038 `Self_LockCoinsXp…` |
| M6 | Chỉ khóa user đích | T027 | T026 `CrossAdmins_ManyRounds_NoDeadlock` khi ép bằng barrier; `CrossAdmins_TargetOnlyLock_Deadlocks` chứng minh điều này tự động |
| M7 | Bỏ kiểm RequestId sau khi khóa | T027, T047 | T026 `Lock_SameRequestId…`, T045 `DeleteRoom_SameRequestId…` |
| M8 | Bỏ bắt lỗi `23505` | T027 | T026 `DuplicateRequestId_TwoAdmins…` |
| M9 | Kiểm role trong controller | T020 | T019 `NonAdmin_61Requests…` |
| M10 | Thiếu `tv` thì bỏ qua so version | T013 | T012 `TokenWithoutVersion_AfterLockThenUnlock_Returns401` |
| M11 | Bỏ kiểm `LockedAt` | T013 | T012 `LockedAtSetBySqlOnly_Returns401` |
| M12 | Bỏ kiểm ở method host | T035 | T033 `Host_LockedAfterJoin_StartEndNextRejected` |
| M13 | Bỏ policy `HubAccess` | T035, T040 | T033 `Connect_LockedOrStaleVersion_NegotiateReturns401` và `…_WebSocketUpgradeReturns401` |
| M14 | Bỏ kiểm ở `SubmitAnswer` | T035 | T033 `Player_LockedAfterJoin_SubmitRejected…` |
| M15 | Kiểm trạng thái phòng trước khi khóa | T047 | T046 `DeleteRoom_BecomesInProgressWhileWaiting…` |
| M16 | Bỏ bước kiểm lại dòng admin sau khi khóa | T027, T047 | T026 `MutualLock_BothPastAuth…`, `UserAction_AdminRevokedWhileWaiting…`; T046 `DeleteRoom_AdminRevokedWhileWaiting…` |
| M17 | Bỏ guard `User` đã track | T040 | T039 `TrackedAdmin…`, `TrackedTarget…` |
| M18 | Cộng bằng `int` | T040 | T038 `Overflow_Returns409WithoutChange` |
| M19 | Kiểm trần bằng `Math.Abs` | T040 | T038 `InvalidDelta_Returns400` |
| M20 | Chốt thưởng khóa `Users` ngược thứ tự `Id` | T040 | T039 `AdjustVsMatchSettlementContainingAdminAndTarget…` |
| M21 | Xóa phòng chỉ khóa dòng admin | T047 | T046b `DeleteVsPracticeSubmit_PlayerWithReward`, `DeleteVsSettlementOfAnotherRoom…`; hai test `*_AdminRowOnlyLock_Deadlocks` chứng minh tự động |
| M22 | Bỏ người có `PracticeSessions` khỏi danh sách khóa | T047 | T046b `DeleteVsPracticeSubmit_HostWithoutReward` |
| M23 | Luôn gửi sự kiện khi xóa phòng | T047 | T045 `DeleteDraftOrFinished_DoesNotBroadcast` |
| M24 | Đọc danh sách khóa trước khi khóa phòng | T047 | T046 `DeleteRoom_SessionCreatedWhileWaitingForRoom…` |
| M25 | Mốc ngày theo nửa đêm UTC | Đợt 8 | T050 `Stats_FinishedToday_UsesVietnamMidnightBoundaries` |
| M26 | Sai cận của khoảng ngày | Đợt 8 | Như M25 |
| M27 | Tính 6 hoặc 8 ngày | Đợt 8 | T050 `Stats_Last7Days_IncludesTodayAndPreviousSix` |
| M28 | Bỏ lọc `Finished` | Đợt 8 | T050 `Stats_OnlyFinishedRoomsCountAsMatches` |
| M29 | Cộng mọi phạm vi AI | Đợt 8 | T050 `Stats_UsersRoomsAiPractice_MatchSeededData` |
| M30 | Bỏ lọc ngày của XP ôn tập | Đợt 8 | Như M29 |
| M31 | Tráo số phòng `Draft` và `Lobby` | Đợt 8 | T050 `Stats_RoomsByStatus_AllFourPresent` |
| M32 | Endpoint hở quyền, bỏ rate limit hoặc ngoài danh sách | Đợt 8 | T051 `AdminEndpoints_AllRequireAdminPolicyAndRateLimit` |
| M33 | Xử lý sai khi client hủy request | Đợt 8 | `AccountAccessItemsTests`, `AccountAccessCancellationTests` (xem Việc treo) |
| M34 | Nhận biết sai tài khoản bị từ chối | T058 | `sessionErrors.test.ts` |
| M35–M36 | Xử lý sai lỗi `JoinRoom` (lần đầu và sau khi nối lại) | T058 | `GameConnectionProvider.test.tsx`, nhóm `JoinRoom` |
| M37–M40 | Gọi `getMe()` sai người, sai lúc hoặc chồng nhau | T058 | `GameConnectionProvider.test.tsx` |
| M41 | Lỗi nào của `getMe()` cũng xóa phiên | T058 | `hostAccountSession.test.tsx` |
| M42 | Bị từ chối nhưng báo mất kết nối | T058 | `gameActionErrors.test.tsx` |
| M43–M44 | Nhận biết hoặc hiển thị sai khi phòng bị xóa | T058 | `sessionErrors.test.ts`, `gameScreen.test.ts`, `PlayPage.test.tsx`, `RoomLivePage.test.tsx` |
| M45 | Coi mọi lỗi 403 khi đăng nhập là tài khoản bị khóa | T058 | `LoginPage.test.tsx` |
| M46 | Phiên cũ thiếu `role` vào được trang quản trị | T058 | `AdminRoute.test.tsx` |
| M47 | Bị khóa giữa trận nhưng không kiểm tài khoản | T058 | `GameConnectionProvider.test.tsx` |
| M48–M51 | Link, route và báo mất quyền hoạt động sai | Đợt 10a | `AppHeader.test.tsx`, `App.admin.test.tsx` |
| M52–M53 | Tìm mới không về trang 1; tên dài không bị cắt gọn | Đợt 10a | `AdminPage.test.tsx` |
| M54 | `PlayPage` bỏ lý do của server | Đợt 10a | `PlayPage.test.tsx` |
| M55–M62, M64–M65 | Hộp thoại ghi và các nút mở thao tác hoạt động sai | Đợt 10b | `adminWrites.test.tsx` |
| M63 | Kiểm số lượng và ghi chú sai | Đợt 10b | `adminAdjustment.test.ts` |
| M66 | Nút thấp hơn 44px | Đợt 10b | `AdminPage.test.tsx` và số đo bằng Chrome |

Lớp có thể che từng mutation và cách test tránh bị che: xem bảng Mutation trong [plan.md](./plan.md). M3, M6 và ca đối chứng của M21 dùng cờ `internal`: test độ nhạy **xanh** khi quan sát được lỗi do mutation gây ra. Các mutation khác, và M21 khi đổi giá trị mặc định của cờ, sửa code tạm: test phải **đỏ**.
