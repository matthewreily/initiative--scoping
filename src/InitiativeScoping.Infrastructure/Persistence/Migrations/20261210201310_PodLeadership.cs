using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace InitiativeScoping.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PodLeadership : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "EngineeringLeaderId",
                table: "Pods",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ProductManagerId",
                table: "Pods",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ScrumMasterId",
                table: "Pods",
                type: "integer",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Pods_EngineeringLeaderId",
                table: "Pods",
                column: "EngineeringLeaderId");

            migrationBuilder.CreateIndex(
                name: "IX_Pods_ProductManagerId",
                table: "Pods",
                column: "ProductManagerId");

            migrationBuilder.CreateIndex(
                name: "IX_Pods_ScrumMasterId",
                table: "Pods",
                column: "ScrumMasterId");

            migrationBuilder.AddForeignKey(
                name: "FK_Pods_People_EngineeringLeaderId",
                table: "Pods",
                column: "EngineeringLeaderId",
                principalTable: "People",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "FK_Pods_People_ProductManagerId",
                table: "Pods",
                column: "ProductManagerId",
                principalTable: "People",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "FK_Pods_People_ScrumMasterId",
                table: "Pods",
                column: "ScrumMasterId",
                principalTable: "People",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Pods_People_EngineeringLeaderId",
                table: "Pods");

            migrationBuilder.DropForeignKey(
                name: "FK_Pods_People_ProductManagerId",
                table: "Pods");

            migrationBuilder.DropForeignKey(
                name: "FK_Pods_People_ScrumMasterId",
                table: "Pods");

            migrationBuilder.DropIndex(
                name: "IX_Pods_EngineeringLeaderId",
                table: "Pods");

            migrationBuilder.DropIndex(
                name: "IX_Pods_ProductManagerId",
                table: "Pods");

            migrationBuilder.DropIndex(
                name: "IX_Pods_ScrumMasterId",
                table: "Pods");

            migrationBuilder.DropColumn(
                name: "EngineeringLeaderId",
                table: "Pods");

            migrationBuilder.DropColumn(
                name: "ProductManagerId",
                table: "Pods");

            migrationBuilder.DropColumn(
                name: "ScrumMasterId",
                table: "Pods");
        }
    }
}
