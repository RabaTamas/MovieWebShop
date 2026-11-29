using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MovieShop.OrderService.Migrations
{
    /// <summary>
    /// Az OrderStatus enum két értékre szűkült (Completed, Cancelled). A megszűnt
    /// állapotú régi sorok Cancelled-re kerülnek: egyik sem adott hozzáférést
    /// (a Pending és a Failed sosem volt teljesített, a Refunded már visszavont),
    /// így jogosultsági esemény sem kell hozzájuk.
    /// </summary>
    public partial class SimplifyOrderStatuses : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                "UPDATE [Orders] SET [Status] = N'Cancelled' WHERE [Status] IN (N'Pending', N'Failed', N'Refunded');");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Az eredeti állapot nem állítható vissza: a régi érték nem maradt meg.
        }
    }
}
