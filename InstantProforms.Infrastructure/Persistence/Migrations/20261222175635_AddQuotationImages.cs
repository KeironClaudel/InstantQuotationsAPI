using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace InstantProforms.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddQuotationImages : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "CreatedByUserId",
                table: "Proforms",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "ProformAttachments",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ProformId = table.Column<Guid>(type: "uuid", nullable: false),
                    StoredFileId = table.Column<Guid>(type: "uuid", nullable: false),
                    Title = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: false),
                    Description = table.Column<string>(type: "character varying(1500)", maxLength: 1500, nullable: true),
                    SortOrder = table.Column<int>(type: "integer", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProformAttachments", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ProformAttachments_Proforms_ProformId",
                        column: x => x.ProformId,
                        principalTable: "Proforms",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_ProformAttachments_StoredFiles_StoredFileId",
                        column: x => x.StoredFileId,
                        principalTable: "StoredFiles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            // Match the backend-only access model used by the other Supabase tables.
            migrationBuilder.Sql("""
                ALTER TABLE public."ProformAttachments" ENABLE ROW LEVEL SECURITY;
                CREATE POLICY "deny_all_anon_authenticated" ON public."ProformAttachments"
                    FOR ALL TO anon, authenticated USING (false) WITH CHECK (false);
                """);

            migrationBuilder.CreateIndex(
                name: "IX_Proforms_CreatedByUserId",
                table: "Proforms",
                column: "CreatedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_ProformAttachments_ProformId",
                table: "ProformAttachments",
                column: "ProformId");

            migrationBuilder.CreateIndex(
                name: "IX_ProformAttachments_StoredFileId",
                table: "ProformAttachments",
                column: "StoredFileId",
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_Proforms_Users_CreatedByUserId",
                table: "Proforms",
                column: "CreatedByUserId",
                principalTable: "Users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Proforms_Users_CreatedByUserId",
                table: "Proforms");

            migrationBuilder.DropTable(
                name: "ProformAttachments");

            migrationBuilder.DropIndex(
                name: "IX_Proforms_CreatedByUserId",
                table: "Proforms");

            migrationBuilder.DropColumn(
                name: "CreatedByUserId",
                table: "Proforms");
        }
    }
}
