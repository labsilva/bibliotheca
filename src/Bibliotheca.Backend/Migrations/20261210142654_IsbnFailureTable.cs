using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Bibliotheca.Backend.Migrations;

/// <inheritdoc />
public partial class IsbnFailureTable : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "IsbnAttemptedAtUtc",
            table: "BookImports",
            type: "TEXT",
            nullable: false,
            defaultValue: "[]");

        migrationBuilder.CreateTable(
            name: "ImportFailureDismissals",
            columns: table => new
            {
                Owner = table.Column<string>(type: "TEXT", nullable: false),
                Isbn = table.Column<string>(type: "TEXT", nullable: false),
                ImportId = table.Column<Guid>(type: "TEXT", nullable: false),
                Position = table.Column<int>(type: "INTEGER", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ImportFailureDismissals", x => new { x.Owner, x.Isbn });
            });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "ImportFailureDismissals");

        migrationBuilder.DropColumn(
            name: "IsbnAttemptedAtUtc",
            table: "BookImports");
    }
}
