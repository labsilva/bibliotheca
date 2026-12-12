using System.Diagnostics.CodeAnalysis;
using Bibliotheca.Backend.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Bibliotheca.Backend.Migrations;

[DbContext(typeof(BibliothecaDbContext))]
[Migration("20261210120000_ProtectManualBookCovers")]
[ExcludeFromCodeCoverage]
public sealed class ProtectManualBookCovers : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "HasManualCover", table: "Books", type: "INTEGER", nullable: false, defaultValue: false);

        // The previous upload endpoint removed the automatic cover's source link.
        // Preserve uncredited covers when their original source cannot be established.
        migrationBuilder.Sql("""
            UPDATE "Books"
            SET "HasManualCover" = 1
            WHERE EXISTS (
                SELECT 1 FROM "BookCover" AS cover
                WHERE cover."BookId" = "Books"."BookId" AND length(cover."Cover") > 0
            ) AND NOT EXISTS (
                SELECT 1 FROM "BookExternalLinks" AS link
                WHERE link."BookId" = "Books"."BookId" AND link."Notes" = 'Book cover'
            );
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""ALTER TABLE "Books" DROP COLUMN "HasManualCover";""");
}
