using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace StudentFleaMarket.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddUnifiedPairChatAndMessageItemContext : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Conversations_ItemId_BuyerId",
                table: "Conversations");

            migrationBuilder.AddColumn<Guid>(
                name: "RelatedItemId",
                table: "Messages",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "PairUser1Id",
                table: "Conversations",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.AddColumn<Guid>(
                name: "PairUser2Id",
                table: "Conversations",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            // 1. Gắn RelatedItemId cho toàn bộ tin nhắn cũ theo hội thoại gốc để giữ ngữ cảnh sản phẩm.
            // 2. Backfill PairUser1Id / PairUser2Id theo chuẩn UUID thứ tự tăng dần.
            // 3. Gộp các hội thoại trùng cặp người dùng (giữ hội thoại có tin nhắn mới nhất).
            migrationBuilder.Sql("""
                UPDATE "Messages" m
                SET "RelatedItemId" = c."ItemId"
                FROM "Conversations" c
                WHERE m."ConversationId" = c."Id"
                  AND m."RelatedItemId" IS NULL;

                UPDATE "Conversations"
                SET "PairUser1Id" = LEAST("BuyerId", "SellerId"),
                    "PairUser2Id" = GREATEST("BuyerId", "SellerId");

                WITH ranked AS (
                    SELECT "Id",
                           "PairUser1Id",
                           "PairUser2Id",
                           "BuyerId",
                           "SellerId",
                           "BuyerUnreadCount",
                           "SellerUnreadCount",
                           FIRST_VALUE("Id") OVER (
                               PARTITION BY "PairUser1Id", "PairUser2Id"
                               ORDER BY COALESCE("LastMessageAt", "CreatedAt") DESC, "Id" DESC
                           ) AS winner_id
                    FROM "Conversations"
                ),
                unread_totals AS (
                    SELECT r.winner_id,
                           SUM(CASE WHEN r."BuyerId" = w."BuyerId" THEN r."BuyerUnreadCount" ELSE r."SellerUnreadCount" END) AS buyer_unread,
                           SUM(CASE WHEN r."SellerId" = w."SellerId" THEN r."SellerUnreadCount" ELSE r."BuyerUnreadCount" END) AS seller_unread
                    FROM ranked r
                    JOIN "Conversations" w ON w."Id" = r.winner_id
                    GROUP BY r.winner_id
                )
                UPDATE "Conversations" c
                SET "BuyerUnreadCount" = u.buyer_unread::int,
                    "SellerUnreadCount" = u.seller_unread::int
                FROM unread_totals u
                WHERE c."Id" = u.winner_id;

                WITH ranked AS (
                    SELECT "Id",
                           FIRST_VALUE("Id") OVER (
                               PARTITION BY "PairUser1Id", "PairUser2Id"
                               ORDER BY COALESCE("LastMessageAt", "CreatedAt") DESC, "Id" DESC
                           ) AS winner_id
                    FROM "Conversations"
                )
                UPDATE "Messages" m
                SET "ConversationId" = r.winner_id
                FROM ranked r
                WHERE m."ConversationId" = r."Id"
                  AND r."Id" <> r.winner_id;

                WITH ranked AS (
                    SELECT "Id",
                           FIRST_VALUE("Id") OVER (
                               PARTITION BY "PairUser1Id", "PairUser2Id"
                               ORDER BY COALESCE("LastMessageAt", "CreatedAt") DESC, "Id" DESC
                           ) AS winner_id
                    FROM "Conversations"
                )
                UPDATE "Reports" rep
                SET "ConversationId" = CASE
                    WHEN rep."MessageId" IS NULL AND EXISTS (
                        SELECT 1 FROM "Reports" existing_rep
                        WHERE existing_rep."ReporterId" = rep."ReporterId"
                          AND existing_rep."ConversationId" = r.winner_id
                          AND existing_rep."MessageId" IS NULL
                          AND existing_rep."Id" <> rep."Id"
                    ) THEN NULL
                    ELSE r.winner_id
                END
                FROM ranked r
                WHERE rep."ConversationId" = r."Id"
                  AND r."Id" <> r.winner_id;

                WITH ranked AS (
                    SELECT "Id",
                           FIRST_VALUE("Id") OVER (
                               PARTITION BY "PairUser1Id", "PairUser2Id"
                               ORDER BY COALESCE("LastMessageAt", "CreatedAt") DESC, "Id" DESC
                           ) AS winner_id
                    FROM "Conversations"
                )
                DELETE FROM "Conversations" c
                USING ranked r
                WHERE c."Id" = r."Id"
                  AND r."Id" <> r.winner_id;
                """);

            migrationBuilder.CreateIndex(
                name: "IX_Messages_RelatedItemId",
                table: "Messages",
                column: "RelatedItemId");

            migrationBuilder.CreateIndex(
                name: "IX_Conversations_ItemId",
                table: "Conversations",
                column: "ItemId");

            migrationBuilder.CreateIndex(
                name: "IX_Conversations_PairUser1Id_PairUser2Id",
                table: "Conversations",
                columns: new[] { "PairUser1Id", "PairUser2Id" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_Messages_Items_RelatedItemId",
                table: "Messages",
                column: "RelatedItemId",
                principalTable: "Items",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Messages_Items_RelatedItemId",
                table: "Messages");

            migrationBuilder.DropIndex(
                name: "IX_Messages_RelatedItemId",
                table: "Messages");

            migrationBuilder.DropIndex(
                name: "IX_Conversations_ItemId",
                table: "Conversations");

            migrationBuilder.DropIndex(
                name: "IX_Conversations_PairUser1Id_PairUser2Id",
                table: "Conversations");

            migrationBuilder.DropColumn(
                name: "RelatedItemId",
                table: "Messages");

            migrationBuilder.DropColumn(
                name: "PairUser1Id",
                table: "Conversations");

            migrationBuilder.DropColumn(
                name: "PairUser2Id",
                table: "Conversations");

            migrationBuilder.CreateIndex(
                name: "IX_Conversations_ItemId_BuyerId",
                table: "Conversations",
                columns: new[] { "ItemId", "BuyerId" },
                unique: true);
        }
    }
}
