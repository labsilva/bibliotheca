using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Bibliotheca.Backend.Migrations;

/// <inheritdoc />
public partial class InitialReadingStatus : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AlterColumn<int>(
            name: "ShelveUserId",
            table: "UsersBooks",
            type: "INTEGER",
            nullable: true,
            oldClrType: typeof(int),
            oldType: "INTEGER");

        migrationBuilder.AlterColumn<int>(
            name: "ShelveId1",
            table: "UsersBooks",
            type: "INTEGER",
            nullable: true,
            oldClrType: typeof(int),
            oldType: "INTEGER");

        migrationBuilder.AddColumn<int>(
            name: "InitialReadingStatus",
            table: "BookImports",
            type: "INTEGER",
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // The previous schema cannot represent a personal record without a shelf.
        // Fail the rollback while such records exist, rather than losing reading data.
        migrationBuilder.Sql("""
            CREATE TEMP TABLE AssertPersonalBooksHaveShelves (MissingShelves INTEGER CHECK (MissingShelves = 0));
            INSERT INTO AssertPersonalBooksHaveShelves
            SELECT count(*) FROM UsersBooks WHERE ShelveId1 IS NULL OR ShelveUserId IS NULL;
            DROP TABLE AssertPersonalBooksHaveShelves;
            """);
        migrationBuilder.DropColumn(
            name: "InitialReadingStatus",
            table: "BookImports");

        migrationBuilder.AlterColumn<int>(
            name: "ShelveUserId",
            table: "UsersBooks",
            type: "INTEGER",
            nullable: false,
            defaultValue: 0,
            oldClrType: typeof(int),
            oldType: "INTEGER",
            oldNullable: true);

        migrationBuilder.AlterColumn<int>(
            name: "ShelveId1",
            table: "UsersBooks",
            type: "INTEGER",
            nullable: false,
            defaultValue: 0,
            oldClrType: typeof(int),
            oldType: "INTEGER",
            oldNullable: true);
    }
}
