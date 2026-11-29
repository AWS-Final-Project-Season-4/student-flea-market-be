using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace StudentFleaMarket.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddRefundLockAndChatOrderEvents : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "RefundNote",
                table: "Payments",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RefundProofImageUrl",
                table: "Payments",
                type: "character varying(350000)",
                maxLength: 350000,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "RefundSubmittedAt",
                table: "Payments",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "RefundedAt",
                table: "Payments",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "MessageType",
                table: "Messages",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<Guid>(
                name: "RelatedTransactionId",
                table: "Messages",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Messages_RelatedTransactionId",
                table: "Messages",
                column: "RelatedTransactionId");

            migrationBuilder.AddForeignKey(
                name: "FK_Messages_Transactions_RelatedTransactionId",
                table: "Messages",
                column: "RelatedTransactionId",
                principalTable: "Transactions",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Messages_Transactions_RelatedTransactionId",
                table: "Messages");

            migrationBuilder.DropIndex(
                name: "IX_Messages_RelatedTransactionId",
                table: "Messages");

            migrationBuilder.DropColumn(
                name: "RefundNote",
                table: "Payments");

            migrationBuilder.DropColumn(
                name: "RefundProofImageUrl",
                table: "Payments");

            migrationBuilder.DropColumn(
                name: "RefundSubmittedAt",
                table: "Payments");

            migrationBuilder.DropColumn(
                name: "RefundedAt",
                table: "Payments");

            migrationBuilder.DropColumn(
                name: "MessageType",
                table: "Messages");

            migrationBuilder.DropColumn(
                name: "RelatedTransactionId",
                table: "Messages");
        }
    }
}
