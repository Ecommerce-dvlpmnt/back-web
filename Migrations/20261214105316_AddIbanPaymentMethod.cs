using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EcommerceBackend.Migrations
{
    /// <inheritdoc />
    public partial class AddIbanPaymentMethod : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterDatabase()
                .Annotation("Npgsql:Enum:order_status", "Cancelled,Confirmed,Delivered,New,Packed,Refused,Returned,Shipped")
                .Annotation("Npgsql:Enum:payment_method", "CashOnDelivery,Iban,Online")
                .Annotation("Npgsql:Enum:payment_status", "Failed,Paid,Pending,Refunded")
                .Annotation("Npgsql:Enum:review_status", "Approved,Pending,Rejected")
                .Annotation("Npgsql:Enum:review_status.review_status", "pending,approved,rejected")
                .Annotation("Npgsql:Enum:shipment_status", "Cancelled,Confirmed,Pending,Problem,Requested,Shipped")
                .OldAnnotation("Npgsql:Enum:order_status", "Cancelled,Confirmed,Delivered,New,Packed,Refused,Returned,Shipped")
                .OldAnnotation("Npgsql:Enum:payment_method", "CashOnDelivery,Online")
                .OldAnnotation("Npgsql:Enum:payment_status", "Failed,Paid,Pending,Refunded")
                .OldAnnotation("Npgsql:Enum:review_status", "Approved,Pending,Rejected")
                .OldAnnotation("Npgsql:Enum:review_status.review_status", "pending,approved,rejected")
                .OldAnnotation("Npgsql:Enum:shipment_status", "Cancelled,Confirmed,Pending,Problem,Requested,Shipped");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterDatabase()
                .Annotation("Npgsql:Enum:order_status", "Cancelled,Confirmed,Delivered,New,Packed,Refused,Returned,Shipped")
                .Annotation("Npgsql:Enum:payment_method", "CashOnDelivery,Online")
                .Annotation("Npgsql:Enum:payment_status", "Failed,Paid,Pending,Refunded")
                .Annotation("Npgsql:Enum:review_status", "Approved,Pending,Rejected")
                .Annotation("Npgsql:Enum:review_status.review_status", "pending,approved,rejected")
                .Annotation("Npgsql:Enum:shipment_status", "Cancelled,Confirmed,Pending,Problem,Requested,Shipped")
                .OldAnnotation("Npgsql:Enum:order_status", "Cancelled,Confirmed,Delivered,New,Packed,Refused,Returned,Shipped")
                .OldAnnotation("Npgsql:Enum:payment_method", "CashOnDelivery,Iban,Online")
                .OldAnnotation("Npgsql:Enum:payment_status", "Failed,Paid,Pending,Refunded")
                .OldAnnotation("Npgsql:Enum:review_status", "Approved,Pending,Rejected")
                .OldAnnotation("Npgsql:Enum:review_status.review_status", "pending,approved,rejected")
                .OldAnnotation("Npgsql:Enum:shipment_status", "Cancelled,Confirmed,Pending,Problem,Requested,Shipped");
        }
    }
}
