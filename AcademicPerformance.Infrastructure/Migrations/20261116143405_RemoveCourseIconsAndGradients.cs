using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AcademicPerformance.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class RemoveCourseIconsAndGradients : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.UpdateData(
                table: "Courses",
                keyColumn: "Id",
                keyValue: 1,
                columns: new[] { "Color", "Icon" },
                values: new object[] { "", "" });

            migrationBuilder.UpdateData(
                table: "Courses",
                keyColumn: "Id",
                keyValue: 2,
                columns: new[] { "Color", "Icon" },
                values: new object[] { "", "" });

            migrationBuilder.UpdateData(
                table: "Courses",
                keyColumn: "Id",
                keyValue: 3,
                columns: new[] { "Color", "Icon" },
                values: new object[] { "", "" });

            migrationBuilder.UpdateData(
                table: "Courses",
                keyColumn: "Id",
                keyValue: 4,
                columns: new[] { "Color", "Icon" },
                values: new object[] { "", "" });

            migrationBuilder.UpdateData(
                table: "Courses",
                keyColumn: "Id",
                keyValue: 5,
                columns: new[] { "Color", "Icon" },
                values: new object[] { "", "" });

            migrationBuilder.UpdateData(
                table: "Courses",
                keyColumn: "Id",
                keyValue: 6,
                columns: new[] { "Color", "Icon" },
                values: new object[] { "", "" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.UpdateData(
                table: "Courses",
                keyColumn: "Id",
                keyValue: 1,
                columns: new[] { "Color", "Icon" },
                values: new object[] { "linear-gradient(135deg,#4facfe,#00c6ff)", "🎓" });

            migrationBuilder.UpdateData(
                table: "Courses",
                keyColumn: "Id",
                keyValue: 2,
                columns: new[] { "Color", "Icon" },
                values: new object[] { "linear-gradient(135deg,#667eea,#764ba2)", "☁️" });

            migrationBuilder.UpdateData(
                table: "Courses",
                keyColumn: "Id",
                keyValue: 3,
                columns: new[] { "Color", "Icon" },
                values: new object[] { "linear-gradient(135deg,#43e97b,#38f9d7)", "🌐" });

            migrationBuilder.UpdateData(
                table: "Courses",
                keyColumn: "Id",
                keyValue: 4,
                columns: new[] { "Color", "Icon" },
                values: new object[] { "linear-gradient(135deg,#fa709a,#fee140)", "🗄️" });

            migrationBuilder.UpdateData(
                table: "Courses",
                keyColumn: "Id",
                keyValue: 5,
                columns: new[] { "Color", "Icon" },
                values: new object[] { "linear-gradient(135deg,#30cfd0,#330867)", "📡" });

            migrationBuilder.UpdateData(
                table: "Courses",
                keyColumn: "Id",
                keyValue: 6,
                columns: new[] { "Color", "Icon" },
                values: new object[] { "linear-gradient(135deg,#f093fb,#f5576c)", "🛠️" });
        }
    }
}
