using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace InitiativeScoping.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class SplitPlatformsApplications : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DELETE FROM \"PodApplications\"; DELETE FROM \"InitiativeApplications\";");
            migrationBuilder.DropForeignKey(
                name: "FK_InitiativeApplications_ApplicationPlatforms_ApplicationPlat~",
                table: "InitiativeApplications");

            migrationBuilder.DropForeignKey(
                name: "FK_PodApplications_ApplicationPlatforms_ApplicationPlatformId",
                table: "PodApplications");

            migrationBuilder.DropTable(
                name: "ApplicationPlatforms");

            migrationBuilder.RenameColumn(
                name: "ApplicationPlatformId",
                table: "PodApplications",
                newName: "ApplicationId");

            migrationBuilder.RenameIndex(
                name: "IX_PodApplications_ApplicationPlatformId",
                table: "PodApplications",
                newName: "IX_PodApplications_ApplicationId");

            migrationBuilder.RenameColumn(
                name: "ApplicationPlatformId",
                table: "InitiativeApplications",
                newName: "ApplicationId");

            migrationBuilder.RenameIndex(
                name: "IX_InitiativeApplications_ApplicationPlatformId",
                table: "InitiativeApplications",
                newName: "IX_InitiativeApplications_ApplicationId");

            migrationBuilder.CreateTable(
                name: "Platforms",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false, collation: "case_insensitive"),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false),
                    Description = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Platforms", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Applications",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false, collation: "case_insensitive"),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false),
                    PlatformId = table.Column<int>(type: "integer", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Applications", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Applications_Platforms_PlatformId",
                        column: x => x.PlatformId,
                        principalTable: "Platforms",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "InitiativePlatforms",
                columns: table => new
                {
                    InitiativeId = table.Column<int>(type: "integer", nullable: false),
                    PlatformId = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InitiativePlatforms", x => new { x.InitiativeId, x.PlatformId });
                    table.ForeignKey(
                        name: "FK_InitiativePlatforms_Initiatives_InitiativeId",
                        column: x => x.InitiativeId,
                        principalTable: "Initiatives",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_InitiativePlatforms_Platforms_PlatformId",
                        column: x => x.PlatformId,
                        principalTable: "Platforms",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "PodPlatforms",
                columns: table => new
                {
                    PodId = table.Column<int>(type: "integer", nullable: false),
                    PlatformId = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PodPlatforms", x => new { x.PodId, x.PlatformId });
                    table.ForeignKey(
                        name: "FK_PodPlatforms_Platforms_PlatformId",
                        column: x => x.PlatformId,
                        principalTable: "Platforms",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PodPlatforms_Pods_PodId",
                        column: x => x.PodId,
                        principalTable: "Pods",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Applications_Name",
                table: "Applications",
                column: "Name",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Applications_PlatformId",
                table: "Applications",
                column: "PlatformId");

            migrationBuilder.CreateIndex(
                name: "IX_InitiativePlatforms_PlatformId",
                table: "InitiativePlatforms",
                column: "PlatformId");

            migrationBuilder.CreateIndex(
                name: "IX_Platforms_Name",
                table: "Platforms",
                column: "Name",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PodPlatforms_PlatformId",
                table: "PodPlatforms",
                column: "PlatformId");

            migrationBuilder.AddForeignKey(
                name: "FK_InitiativeApplications_Applications_ApplicationId",
                table: "InitiativeApplications",
                column: "ApplicationId",
                principalTable: "Applications",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_PodApplications_Applications_ApplicationId",
                table: "PodApplications",
                column: "ApplicationId",
                principalTable: "Applications",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DELETE FROM \"PodApplications\"; DELETE FROM \"InitiativeApplications\";");
            migrationBuilder.DropForeignKey(
                name: "FK_InitiativeApplications_Applications_ApplicationId",
                table: "InitiativeApplications");

            migrationBuilder.DropForeignKey(
                name: "FK_PodApplications_Applications_ApplicationId",
                table: "PodApplications");

            migrationBuilder.DropTable(
                name: "Applications");

            migrationBuilder.DropTable(
                name: "InitiativePlatforms");

            migrationBuilder.DropTable(
                name: "PodPlatforms");

            migrationBuilder.DropTable(
                name: "Platforms");

            migrationBuilder.RenameColumn(
                name: "ApplicationId",
                table: "PodApplications",
                newName: "ApplicationPlatformId");

            migrationBuilder.RenameIndex(
                name: "IX_PodApplications_ApplicationId",
                table: "PodApplications",
                newName: "IX_PodApplications_ApplicationPlatformId");

            migrationBuilder.RenameColumn(
                name: "ApplicationId",
                table: "InitiativeApplications",
                newName: "ApplicationPlatformId");

            migrationBuilder.RenameIndex(
                name: "IX_InitiativeApplications_ApplicationId",
                table: "InitiativeApplications",
                newName: "IX_InitiativeApplications_ApplicationPlatformId");

            migrationBuilder.CreateTable(
                name: "ApplicationPlatforms",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false, collation: "case_insensitive")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ApplicationPlatforms", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ApplicationPlatforms_Name",
                table: "ApplicationPlatforms",
                column: "Name",
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_InitiativeApplications_ApplicationPlatforms_ApplicationPlat~",
                table: "InitiativeApplications",
                column: "ApplicationPlatformId",
                principalTable: "ApplicationPlatforms",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_PodApplications_ApplicationPlatforms_ApplicationPlatformId",
                table: "PodApplications",
                column: "ApplicationPlatformId",
                principalTable: "ApplicationPlatforms",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }
    }
}
