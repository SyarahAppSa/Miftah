using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MiftahBiz.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class FiveServices : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // خدمات مفتاح الخمس: إضافة سائق وتعديل الرصيد تُفعّل للشركات الموجودة (يبقى الإيقاف لكل شركة من الأدمن)
            migrationBuilder.Sql("""UPDATE "Companies" SET "Services" = "Services" || ',drivers' WHERE NOT ("Services" ~ '(^|,)drivers(,|$)');""");
            migrationBuilder.Sql("""UPDATE "Companies" SET "Services" = "Services" || ',transfers' WHERE NOT ("Services" ~ '(^|,)transfers(,|$)');""");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""UPDATE "Companies" SET "Services" = regexp_replace("Services", ',?drivers', '');""");
        }
    }
}
