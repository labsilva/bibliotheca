using System.Diagnostics.CodeAnalysis;
using Bibliotheca.Backend.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Bibliotheca.Backend.Migrations;

[DbContext(typeof(BibliothecaDbContext))]
[Migration("20261130230000_PersonalWishlist")]
[ExcludeFromCodeCoverage]
public sealed class PersonalWishlist : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "WishlistEntries",
            columns: table => new
            {
                Id = table.Column<int>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                UserId = table.Column<int>(type: "INTEGER", nullable: false),
                EditionKey = table.Column<string>(type: "TEXT", nullable: false),
                BookId = table.Column<int>(type: "INTEGER", nullable: true),
                Title = table.Column<string>(type: "TEXT", nullable: false),
                Author = table.Column<string>(type: "TEXT", nullable: true),
                Isbn = table.Column<string>(type: "TEXT", nullable: true),
                CoverUrl = table.Column<string>(type: "TEXT", nullable: true),
                SourceUrl = table.Column<string>(type: "TEXT", nullable: true),
                ProviderId = table.Column<string>(type: "TEXT", nullable: true),
                ExternalId = table.Column<string>(type: "TEXT", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_WishlistEntries", entry => entry.Id);
                table.ForeignKey("FK_WishlistEntries_Books_BookId", entry => entry.BookId, "Books",
                    "BookId", onDelete: ReferentialAction.Cascade);
                table.ForeignKey("FK_WishlistEntries_Users_UserId", entry => entry.UserId, "Users",
                    "Id", onDelete: ReferentialAction.Cascade);
            });
        migrationBuilder.CreateIndex("IX_WishlistEntries_BookId", "WishlistEntries", "BookId");
        migrationBuilder.CreateIndex("IX_WishlistEntries_UserId_EditionKey", "WishlistEntries",
            new[] { "UserId", "EditionKey" }, unique: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.DropTable("WishlistEntries");
}
