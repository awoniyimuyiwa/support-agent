using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Infrastructure.EntityFrameworkCore.Migrations
{
    /// <inheritdoc />
    public partial class AddDocumentCategoryColumnToTicketsTable : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "DocumentCategoryId",
                table: "Tickets",
                type: "bigint",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Tickets_DocumentCategoryId",
                table: "Tickets",
                column: "DocumentCategoryId");

            migrationBuilder.AddForeignKey(
                name: "FK_Tickets_DocumentCategories_DocumentCategoryId",
                table: "Tickets",
                column: "DocumentCategoryId",
                principalTable: "DocumentCategories",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Tickets_DocumentCategories_DocumentCategoryId",
                table: "Tickets");

            migrationBuilder.DropIndex(
                name: "IX_Tickets_DocumentCategoryId",
                table: "Tickets");

            migrationBuilder.DropColumn(
                name: "DocumentCategoryId",
                table: "Tickets");
        }
    }
}
