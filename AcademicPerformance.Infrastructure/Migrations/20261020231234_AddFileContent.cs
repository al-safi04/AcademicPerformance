using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AcademicPerformance.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddFileContent : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ContentType",
                table: "Files",
                type: "nvarchar(max)",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<byte[]>(
                name: "FileData",
                table: "Files",
                type: "varbinary(max)",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "FileSize",
                table: "Files",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.UpdateData(
                table: "Files",
                keyColumn: "Id",
                keyValue: 1,
                columns: new[] { "ContentType", "FileData", "FileSize" },
                values: new object[] { "", null, 0L });

            migrationBuilder.UpdateData(
                table: "Files",
                keyColumn: "Id",
                keyValue: 2,
                columns: new[] { "ContentType", "FileData", "FileSize" },
                values: new object[] { "", null, 0L });

            migrationBuilder.UpdateData(
                table: "Files",
                keyColumn: "Id",
                keyValue: 3,
                columns: new[] { "ContentType", "FileData", "FileSize" },
                values: new object[] { "", null, 0L });

            migrationBuilder.UpdateData(
                table: "Files",
                keyColumn: "Id",
                keyValue: 4,
                columns: new[] { "ContentType", "FileData", "FileSize" },
                values: new object[] { "", null, 0L });

            migrationBuilder.UpdateData(
                table: "Files",
                keyColumn: "Id",
                keyValue: 5,
                columns: new[] { "ContentType", "FileData", "FileSize" },
                values: new object[] { "", null, 0L });

            migrationBuilder.UpdateData(
                table: "Files",
                keyColumn: "Id",
                keyValue: 6,
                columns: new[] { "ContentType", "FileData", "FileSize" },
                values: new object[] { "", null, 0L });

            migrationBuilder.UpdateData(
                table: "Files",
                keyColumn: "Id",
                keyValue: 7,
                columns: new[] { "ContentType", "FileData", "FileSize" },
                values: new object[] { "", null, 0L });

            migrationBuilder.UpdateData(
                table: "Files",
                keyColumn: "Id",
                keyValue: 8,
                columns: new[] { "ContentType", "FileData", "FileSize" },
                values: new object[] { "", null, 0L });

            migrationBuilder.UpdateData(
                table: "Files",
                keyColumn: "Id",
                keyValue: 9,
                columns: new[] { "ContentType", "FileData", "FileSize" },
                values: new object[] { "", null, 0L });

            migrationBuilder.UpdateData(
                table: "Files",
                keyColumn: "Id",
                keyValue: 10,
                columns: new[] { "ContentType", "FileData", "FileSize" },
                values: new object[] { "", null, 0L });

            migrationBuilder.UpdateData(
                table: "Files",
                keyColumn: "Id",
                keyValue: 11,
                columns: new[] { "ContentType", "FileData", "FileSize" },
                values: new object[] { "", null, 0L });

            migrationBuilder.UpdateData(
                table: "Files",
                keyColumn: "Id",
                keyValue: 12,
                columns: new[] { "ContentType", "FileData", "FileSize" },
                values: new object[] { "", null, 0L });

            migrationBuilder.UpdateData(
                table: "Files",
                keyColumn: "Id",
                keyValue: 13,
                columns: new[] { "ContentType", "FileData", "FileSize" },
                values: new object[] { "", null, 0L });

            migrationBuilder.UpdateData(
                table: "Files",
                keyColumn: "Id",
                keyValue: 14,
                columns: new[] { "ContentType", "FileData", "FileSize" },
                values: new object[] { "", null, 0L });

            migrationBuilder.UpdateData(
                table: "Files",
                keyColumn: "Id",
                keyValue: 15,
                columns: new[] { "ContentType", "FileData", "FileSize" },
                values: new object[] { "", null, 0L });

            migrationBuilder.UpdateData(
                table: "Files",
                keyColumn: "Id",
                keyValue: 16,
                columns: new[] { "ContentType", "FileData", "FileSize" },
                values: new object[] { "", null, 0L });

            migrationBuilder.UpdateData(
                table: "Files",
                keyColumn: "Id",
                keyValue: 17,
                columns: new[] { "ContentType", "FileData", "FileSize" },
                values: new object[] { "", null, 0L });

            migrationBuilder.UpdateData(
                table: "Files",
                keyColumn: "Id",
                keyValue: 18,
                columns: new[] { "ContentType", "FileData", "FileSize" },
                values: new object[] { "", null, 0L });

            migrationBuilder.UpdateData(
                table: "Files",
                keyColumn: "Id",
                keyValue: 19,
                columns: new[] { "ContentType", "FileData", "FileSize" },
                values: new object[] { "", null, 0L });

            migrationBuilder.UpdateData(
                table: "Files",
                keyColumn: "Id",
                keyValue: 20,
                columns: new[] { "ContentType", "FileData", "FileSize" },
                values: new object[] { "", null, 0L });

            migrationBuilder.UpdateData(
                table: "Files",
                keyColumn: "Id",
                keyValue: 21,
                columns: new[] { "ContentType", "FileData", "FileSize" },
                values: new object[] { "", null, 0L });

            migrationBuilder.UpdateData(
                table: "Files",
                keyColumn: "Id",
                keyValue: 22,
                columns: new[] { "ContentType", "FileData", "FileSize" },
                values: new object[] { "", null, 0L });

            migrationBuilder.UpdateData(
                table: "Files",
                keyColumn: "Id",
                keyValue: 23,
                columns: new[] { "ContentType", "FileData", "FileSize" },
                values: new object[] { "", null, 0L });

            migrationBuilder.UpdateData(
                table: "Files",
                keyColumn: "Id",
                keyValue: 24,
                columns: new[] { "ContentType", "FileData", "FileSize" },
                values: new object[] { "", null, 0L });

            migrationBuilder.UpdateData(
                table: "Files",
                keyColumn: "Id",
                keyValue: 25,
                columns: new[] { "ContentType", "FileData", "FileSize" },
                values: new object[] { "", null, 0L });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ContentType",
                table: "Files");

            migrationBuilder.DropColumn(
                name: "FileData",
                table: "Files");

            migrationBuilder.DropColumn(
                name: "FileSize",
                table: "Files");
        }
    }
}
