using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MovieShop.OrderService.Migrations
{
    /// <inheritdoc />
    public partial class RemoveShippingAddressId : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ShippingAddressId",
                table: "Orders");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "ShippingAddressId",
                table: "Orders",
                type: "int",
                nullable: true);
        }
    }
}
