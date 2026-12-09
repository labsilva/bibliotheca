using Bibliotheca.Backend.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Bibliotheca.Backend.Migrations;

[DbContext(typeof(BibliothecaDbContext))]
[Migration("20261208190000_TrackImportRetries")]
public sealed class TrackImportRetries : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "ImportRetryLinks",
            columns: table => new
            {
                SourceImportId = table.Column<Guid>(type: "TEXT", nullable: false),
                SourcePosition = table.Column<int>(type: "INTEGER", nullable: false),
                RetryImportId = table.Column<Guid>(type: "TEXT", nullable: false),
                RetryPosition = table.Column<int>(type: "INTEGER", nullable: false)
            },
            constraints: table => table.PrimaryKey("PK_ImportRetryLinks",
                row => new { row.SourceImportId, row.SourcePosition, row.RetryImportId }));
        migrationBuilder.CreateIndex("IX_ImportRetryLinks_RetryImportId_RetryPosition",
            "ImportRetryLinks", new[] { "RetryImportId", "RetryPosition" });
    }

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.DropTable("ImportRetryLinks");
}
