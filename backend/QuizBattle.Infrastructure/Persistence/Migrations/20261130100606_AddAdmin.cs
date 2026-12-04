using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace QuizBattle.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddAdmin : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "LockedAt",
                table: "Users",
                type: "timestamptz",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Role",
                table: "Users",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "user");

            migrationBuilder.AddColumn<int>(
                name: "TokenVersion",
                table: "Users",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<Guid>(
                name: "AdminActionId",
                table: "CoinTransactions",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "AdminActions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    RequestId = table.Column<Guid>(type: "uuid", nullable: false),
                    AdminUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    Action = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    TargetUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    TargetRoomId = table.Column<Guid>(type: "uuid", nullable: true),
                    TargetRoomCode = table.Column<string>(type: "character varying(6)", maxLength: 6, nullable: true),
                    Amount = table.Column<int>(type: "integer", nullable: true),
                    Note = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AdminActions", x => x.Id);
                    table.CheckConstraint("CK_AdminActions_Shape", "(\"Action\" IN ('lock_user', 'unlock_user') AND \"TargetUserId\" IS NOT NULL AND \"TargetRoomId\" IS NULL AND \"TargetRoomCode\" IS NULL AND \"Amount\" IS NULL AND \"Note\" IS NULL) OR (\"Action\" = 'delete_room' AND \"TargetUserId\" IS NULL AND \"TargetRoomId\" IS NOT NULL AND \"TargetRoomCode\" IS NOT NULL AND \"Amount\" IS NULL AND \"Note\" IS NULL) OR (\"Action\" IN ('adjust_coins', 'adjust_xp') AND \"TargetUserId\" IS NOT NULL AND \"TargetRoomId\" IS NULL AND \"TargetRoomCode\" IS NULL AND \"Amount\" IS NOT NULL AND \"Amount\" <> 0 AND \"Note\" IS NOT NULL)");
                    table.ForeignKey(
                        name: "FK_AdminActions_Users_AdminUserId",
                        column: x => x.AdminUserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "XpAdjustments",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    Delta = table.Column<int>(type: "integer", nullable: false),
                    AdminActionId = table.Column<Guid>(type: "uuid", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_XpAdjustments", x => x.Id);
                    table.CheckConstraint("CK_XpAdjustments_Delta_NonZero", "\"Delta\" <> 0");
                    table.ForeignKey(
                        name: "FK_XpAdjustments_AdminActions_AdminActionId",
                        column: x => x.AdminActionId,
                        principalTable: "AdminActions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_XpAdjustments_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.AddCheckConstraint(
                name: "CK_Users_Role",
                table: "Users",
                sql: "\"Role\" IN ('user', 'admin')");

            migrationBuilder.CreateIndex(
                name: "IX_CoinTransactions_AdminActionId",
                table: "CoinTransactions",
                column: "AdminActionId",
                unique: true,
                filter: "\"AdminActionId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_AdminActions_AdminUserId",
                table: "AdminActions",
                column: "AdminUserId");

            migrationBuilder.CreateIndex(
                name: "IX_AdminActions_CreatedAt_Id",
                table: "AdminActions",
                columns: new[] { "CreatedAt", "Id" },
                descending: new bool[0]);

            migrationBuilder.CreateIndex(
                name: "IX_AdminActions_RequestId",
                table: "AdminActions",
                column: "RequestId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_XpAdjustments_AdminActionId",
                table: "XpAdjustments",
                column: "AdminActionId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_XpAdjustments_UserId",
                table: "XpAdjustments",
                column: "UserId");

            migrationBuilder.AddForeignKey(
                name: "FK_CoinTransactions_AdminActions_AdminActionId",
                table: "CoinTransactions",
                column: "AdminActionId",
                principalTable: "AdminActions",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            // Sửa tay so với bản EF sinh ra: DROP đứng ngay trước ADD trong cùng transaction của migration, và đứng sau khi
            // cột AdminActionId đã có, nên bảng không lúc nào thiếu CHECK với phiên khác.
            migrationBuilder.DropCheckConstraint(
                name: "CK_CoinTransactions_ReasonShape",
                table: "CoinTransactions");

            migrationBuilder.AddCheckConstraint(
                name: "CK_CoinTransactions_ReasonShape",
                table: "CoinTransactions",
                sql: "(\"Reason\" = 'MatchReward' AND \"Amount\" > 0 AND \"UserAvatarItemId\" IS NULL AND \"AdminActionId\" IS NULL) OR (\"Reason\" = 'ShopPurchase' AND \"Amount\" < 0 AND \"UserAvatarItemId\" IS NOT NULL AND \"AdminActionId\" IS NULL) OR (\"Reason\" = 'AdminAdjustment' AND \"UserAvatarItemId\" IS NULL AND \"MatchRewardId\" IS NULL AND \"RoomId\" IS NULL AND \"AdminActionId\" IS NOT NULL)");

            // Bật RLS cho bảng mới, không tạo policy (giống AddAvatarShop): Data API của Supabase không đọc/ghi được gì.
            migrationBuilder.Sql("ALTER TABLE \"AdminActions\" ENABLE ROW LEVEL SECURITY;");
            migrationBuilder.Sql("ALTER TABLE \"XpAdjustments\" ENABLE ROW LEVEL SECURITY;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_CoinTransactions_AdminActions_AdminActionId",
                table: "CoinTransactions");

            migrationBuilder.DropTable(
                name: "XpAdjustments");

            migrationBuilder.DropTable(
                name: "AdminActions");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Users_Role",
                table: "Users");

            migrationBuilder.DropIndex(
                name: "IX_CoinTransactions_AdminActionId",
                table: "CoinTransactions");

            migrationBuilder.DropCheckConstraint(
                name: "CK_CoinTransactions_ReasonShape",
                table: "CoinTransactions");

            migrationBuilder.DropColumn(
                name: "LockedAt",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "Role",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "TokenVersion",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "AdminActionId",
                table: "CoinTransactions");

            migrationBuilder.AddCheckConstraint(
                name: "CK_CoinTransactions_ReasonShape",
                table: "CoinTransactions",
                sql: "(\"Reason\" = 'MatchReward' AND \"Amount\" > 0 AND \"UserAvatarItemId\" IS NULL) OR (\"Reason\" = 'ShopPurchase' AND \"Amount\" < 0 AND \"UserAvatarItemId\" IS NOT NULL)");
        }
    }
}
