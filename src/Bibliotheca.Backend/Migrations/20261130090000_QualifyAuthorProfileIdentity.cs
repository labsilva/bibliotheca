using System.Diagnostics.CodeAnalysis;
using Bibliotheca.Backend.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Bibliotheca.Backend.Migrations;

[DbContext(typeof(BibliothecaDbContext))]
[Migration("20261130090000_QualifyAuthorProfileIdentity")]
[ExcludeFromCodeCoverage]
public sealed class QualifyAuthorProfileIdentity : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>("SourceAuthorProviderId", "Authors", type: "TEXT", nullable: true);
        migrationBuilder.Sql("""
            UPDATE "Authors"
            SET "SourceAuthorProviderId" = 'openLibrary'
            WHERE "SourceAuthorKey" GLOB '/authors/OL[0-9]*A'
              AND substr("SourceAuthorKey", 12, length("SourceAuthorKey") - 12) NOT GLOB '*[^0-9]*'
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropColumn("SourceAuthorProviderId", "Authors");
}
