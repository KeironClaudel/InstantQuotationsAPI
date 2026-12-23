using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace InstantProforms.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddQuotationAttachmentSections : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "SectionId",
                table: "ProformAttachments",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "ProformAttachmentSections",
                columns: table => new
                {
                    ProformId = table.Column<Guid>(type: "uuid", nullable: false),
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Title = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: false),
                    Description = table.Column<string>(type: "character varying(1500)", maxLength: 1500, nullable: true),
                    KeepOriginalResolution = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProformAttachmentSections", x => new { x.ProformId, x.Id });
                    table.ForeignKey(
                        name: "FK_ProformAttachmentSections_Proforms_ProformId",
                        column: x => x.ProformId,
                        principalTable: "Proforms",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.Sql("""
                ALTER TABLE public."ProformAttachmentSections" ENABLE ROW LEVEL SECURITY;
                CREATE POLICY "deny_all_anon_authenticated" ON public."ProformAttachmentSections"
                    FOR ALL TO anon, authenticated USING (false) WITH CHECK (false);

                INSERT INTO public."ProformAttachmentSections"
                    ("ProformId", "Id", "Title", "Description", "KeepOriginalResolution")
                SELECT "ProformId", "Id", "Title", "Description", false
                FROM public."ProformAttachments";
                UPDATE public."ProformAttachments" SET "SectionId" = "Id" WHERE "SectionId" IS NULL;
                """);

            migrationBuilder.CreateIndex(
                name: "IX_ProformAttachments_ProformId_SectionId",
                table: "ProformAttachments",
                columns: new[] { "ProformId", "SectionId" });

            migrationBuilder.AddForeignKey(
                name: "FK_ProformAttachments_ProformAttachmentSections_ProformId_Sect~",
                table: "ProformAttachments",
                columns: new[] { "ProformId", "SectionId" },
                principalTable: "ProformAttachmentSections",
                principalColumns: new[] { "ProformId", "Id" },
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_ProformAttachments_ProformAttachmentSections_ProformId_Sect~",
                table: "ProformAttachments");

            migrationBuilder.DropTable(
                name: "ProformAttachmentSections");

            migrationBuilder.DropIndex(
                name: "IX_ProformAttachments_ProformId_SectionId",
                table: "ProformAttachments");

            migrationBuilder.DropColumn(
                name: "SectionId",
                table: "ProformAttachments");
        }
    }
}
