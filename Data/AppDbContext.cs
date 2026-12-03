using EcommerceBackend.Domain;
using EcommerceBackend.Domain.Entities;
using EcommerceBackend.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace EcommerceBackend.Data;

public class AppDbContext : DbContext
{
    public AppDbContext(DbContextOptions<AppDbContext> options) : base(options) { }

    public DbSet<Supplier> Suppliers => Set<Supplier>();
    public DbSet<Category> Categories => Set<Category>();
    public DbSet<Product> Products => Set<Product>();
    public DbSet<ProductImage> ProductImages => Set<ProductImage>();
    public DbSet<ProductRelated> ProductRelated => Set<ProductRelated>();
    public DbSet<Campaign> Campaigns => Set<Campaign>();
    public DbSet<CampaignProduct> CampaignProducts => Set<CampaignProduct>();
    public DbSet<Order> Orders => Set<Order>();
    public DbSet<OrderItem> OrderItems => Set<OrderItem>();
    public DbSet<OrderShipment> OrderShipments => Set<OrderShipment>();
    public DbSet<Admin> Admins => Set<Admin>();
    public DbSet<OrderStatusHistory> OrderStatusHistory => Set<OrderStatusHistory>();
    public DbSet<PartnerDeposit> PartnerDeposits => Set<PartnerDeposit>();
    public DbSet<AdSpend> AdSpends => Set<AdSpend>();
    public DbSet<Review> Reviews => Set<Review>();
    public DbSet<Partner> Partners => Set<Partner>();
    public DbSet<PartnerPayoutRequest> PartnerPayoutRequests => Set<PartnerPayoutRequest>();
    public DbSet<PromoCode> PromoCodes => Set<PromoCode>();
    public DbSet<AdminAuditLog> AdminAuditLogs => Set<AdminAuditLog>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasPostgresEnum<ReviewStatus>("review_status");
        ConfigureSuppliers(modelBuilder);
        ConfigureCategories(modelBuilder);
        ConfigureProducts(modelBuilder);
        ConfigureProductImages(modelBuilder);
        ConfigureProductRelated(modelBuilder);
        ConfigureCampaigns(modelBuilder);
        ConfigureCampaignProducts(modelBuilder);
        ConfigureOrders(modelBuilder);
        ConfigureOrderItems(modelBuilder);
        ConfigureOrderShipments(modelBuilder);
        ConfigureAdmins(modelBuilder);
        ConfigureOrderStatusHistory(modelBuilder);
        ConfigurePartnerDeposits(modelBuilder);
        ConfigureAdSpends(modelBuilder);
        ConfigureReviews(modelBuilder);
        ConfigurePartners(modelBuilder);
        ConfigurePartnerPayoutRequests(modelBuilder);
        ConfigurePromoCodes(modelBuilder);
        ConfigureAdminAuditLogs(modelBuilder);
    }

    private static void ConfigurePromoCodes(ModelBuilder b)
    {
        var e = b.Entity<PromoCode>();
        e.ToTable("PromoCodes");
        e.HasKey(x => x.Id);
        e.Property(x => x.Id).HasColumnName("Id").HasDefaultValueSql("gen_random_uuid()");
        e.Property(x => x.Code).HasColumnName("Code").HasMaxLength(32).IsRequired();
        e.Property(x => x.DiscountPercent).HasColumnName("DiscountPercent").HasPrecision(5, 2).IsRequired();
        e.Property(x => x.MaxUses).HasColumnName("MaxUses");
        e.Property(x => x.UsedCount).HasColumnName("UsedCount").HasDefaultValue(0);
        e.Property(x => x.IsActive).HasColumnName("IsActive").HasDefaultValue(true);
        e.Property(x => x.CreatedByTelegramUserId).HasColumnName("CreatedByTelegramUserId");
        e.Property(x => x.CreatedAt).HasColumnName("CreatedAt").HasColumnType("timestamptz").HasDefaultValueSql("CURRENT_TIMESTAMP");

        e.HasIndex(x => x.Code).IsUnique().HasDatabaseName("PromoCodes_Code_key");
    }

    private static void ConfigurePartnerPayoutRequests(ModelBuilder b)
    {
        var e = b.Entity<PartnerPayoutRequest>();
        e.ToTable("ReferralPayoutRequests");
        e.HasKey(x => x.Id);
        e.Property(x => x.Id).HasColumnName("Id").HasDefaultValueSql("gen_random_uuid()");
        e.Property(x => x.PartnerId).HasColumnName("PartnerId").IsRequired();
        e.Property(x => x.Amount).HasColumnName("Amount").HasPrecision(12, 2).IsRequired();
        e.Property(x => x.CardNumber).HasColumnName("CardNumber").HasMaxLength(30).IsRequired();
        e.Property(x => x.CardHolderName).HasColumnName("CardHolderName").HasMaxLength(150);
        e.Property(x => x.Status).HasColumnName("Status").HasMaxLength(20).HasConversion<string>().HasDefaultValue(PayoutRequestStatus.Pending);
        e.Property(x => x.AdminComment).HasColumnName("AdminComment").HasMaxLength(500);
        e.Property(x => x.CreatedAt).HasColumnName("CreatedAt").HasColumnType("timestamptz").HasDefaultValueSql("CURRENT_TIMESTAMP");
        e.Property(x => x.ProcessedAt).HasColumnName("ProcessedAt").HasColumnType("timestamptz");

        e.HasIndex(x => x.PartnerId).HasDatabaseName("IX_PartnerPayoutRequests_PartnerId");
        e.HasIndex(x => x.Status).HasDatabaseName("IX_PartnerPayoutRequests_Status");

        e.HasOne(x => x.Partner)
            .WithMany(x => x.PayoutRequests)
            .HasForeignKey(x => x.PartnerId)
            .HasConstraintName("PartnerPayoutRequests_PartnerId_fkey")
            .OnDelete(DeleteBehavior.Cascade);
    }

    private static void ConfigurePartners(ModelBuilder b)
    {
        var e = b.Entity<Partner>();
        e.ToTable("Referrals");
        e.HasKey(x => x.Id);
        e.Property(x => x.Id).HasColumnName("Id").HasDefaultValueSql("gen_random_uuid()");
        e.Property(x => x.TelegramUserId).HasColumnName("TelegramUserId").IsRequired();
        e.Property(x => x.Name).HasColumnName("Name").HasMaxLength(100).IsRequired();
        e.Property(x => x.ReferralCode).HasColumnName("ReferralCode").HasMaxLength(32).IsRequired();
        e.Property(x => x.CardNumber).HasColumnName("CardNumber").HasMaxLength(30);
        e.Property(x => x.CardHolderName).HasColumnName("CardHolderName").HasMaxLength(150);
        e.Property(x => x.CommissionPercent).HasColumnName("CommissionPercent").HasPrecision(5, 2).HasDefaultValue(5.0m);
        e.Property(x => x.TotalEarned).HasColumnName("TotalEarned").HasPrecision(12, 2).HasDefaultValue(0m);
        e.Property(x => x.InvitedByPartnerId).HasColumnName("InvitedByPartnerId");
        e.Property(x => x.CreatedAt).HasColumnName("CreatedAt").HasColumnType("timestamptz").HasDefaultValueSql("CURRENT_TIMESTAMP");

        e.HasIndex(x => x.InvitedByPartnerId).HasDatabaseName("IX_Referrals_InvitedByPartnerId");

        e.HasIndex(x => x.ReferralCode).IsUnique().HasDatabaseName("Partners_ReferralCode_key");
        e.HasIndex(x => x.TelegramUserId).IsUnique().HasDatabaseName("Partners_TelegramUserId_key");
    }

    private static void ConfigureSuppliers(ModelBuilder b)
    {
        var e = b.Entity<Supplier>();
        e.ToTable("Suppliers");
        e.HasKey(x => x.Id);
        e.Property(x => x.Id).HasColumnName("Id").HasDefaultValueSql("gen_random_uuid()");
        e.Property(x => x.Name).HasColumnName("Name").HasMaxLength(100).IsRequired();
        e.Property(x => x.Contact).HasColumnName("Contact").HasMaxLength(150);
        e.Property(x => x.City).HasColumnName("City").HasMaxLength(100);
        e.Property(x => x.Notes).HasColumnName("Notes");
        e.Property(x => x.IsActive).HasColumnName("IsActive").HasDefaultValue(true);
    }

    private static void ConfigureCategories(ModelBuilder b)
    {
        var e = b.Entity<Category>();
        e.ToTable("Categories");
        e.HasKey(x => x.Id);
        e.Property(x => x.Id).HasColumnName("Id").HasDefaultValueSql("gen_random_uuid()");
        e.Property(x => x.Name).HasColumnName("Name").HasMaxLength(100).IsRequired();
        e.Property(x => x.Slug).HasColumnName("Slug").HasMaxLength(100).IsRequired();
        e.Property(x => x.ParentId).HasColumnName("ParentId");
        e.Property(x => x.SortOrder).HasColumnName("SortOrder").HasDefaultValue(0);
        e.Property(x => x.IsActive).HasColumnName("IsActive").HasDefaultValue(true);
        e.Property(x => x.FilterSchema).HasColumnName("FilterSchema").HasColumnType("jsonb").HasDefaultValueSql("'{}'::jsonb");
        e.Property(x => x.MetaTitle).HasColumnName("MetaTitle").HasMaxLength(255);
        e.Property(x => x.MetaDescription).HasColumnName("MetaDescription");

        e.HasIndex(x => x.Slug).IsUnique().HasDatabaseName("Categories_Slug_key");

        e.HasOne(x => x.Parent)
            .WithMany(x => x.Children)
            .HasForeignKey(x => x.ParentId)
            .HasConstraintName("Categories_ParentId_fkey")
            .OnDelete(DeleteBehavior.SetNull);
    }

    private static void ConfigureProducts(ModelBuilder b)
    {
        var e = b.Entity<Product>();
        e.ToTable("Products");
        e.HasKey(x => x.Id);
        e.Property(x => x.Id).HasColumnName("Id").HasDefaultValueSql("gen_random_uuid()");
        e.Property(x => x.CategoryId).HasColumnName("CategoryId");
        e.Property(x => x.SupplierId).HasColumnName("SupplierId");
        e.Property(x => x.Sku).HasColumnName("Sku").HasMaxLength(50).IsRequired();
        e.Property(x => x.Name).HasColumnName("Name").HasMaxLength(200).IsRequired();
        e.Property(x => x.Slug).HasColumnName("Slug").HasMaxLength(200).IsRequired();
        e.Property(x => x.Description).HasColumnName("Description");
        e.Property(x => x.DropPrice).HasColumnName("DropPrice").HasPrecision(10, 2).HasDefaultValue(0m);
        e.Property(x => x.Price).HasColumnName("Price").HasPrecision(10, 2).IsRequired();
        e.Property(x => x.OldPrice).HasColumnName("OldPrice").HasPrecision(10, 2);
        e.Property(x => x.Stock).HasColumnName("Stock").HasDefaultValue(0);
        e.Property(x => x.StockUpdatedAt).HasColumnName("StockUpdatedAt").HasColumnType("timestamptz");
        e.Property(x => x.MainImageUrl).HasColumnName("MainImageUrl");
        e.Property(x => x.Attributes).HasColumnName("Attributes").HasColumnType("jsonb").HasDefaultValueSql("'{}'::jsonb");
        e.Property(x => x.MetaTitle).HasColumnName("MetaTitle").HasMaxLength(255);
        e.Property(x => x.MetaDescription).HasColumnName("MetaDescription");
        e.Property(x => x.WeightKg).HasColumnName("WeightKg").HasPrecision(5, 2);
        e.Property(x => x.IsActive).HasColumnName("IsActive").HasDefaultValue(true);
        e.Property(x => x.CreatedAt).HasColumnName("CreatedAt").HasColumnType("timestamptz").HasDefaultValueSql("CURRENT_TIMESTAMP");
        e.Property(x => x.UpdatedAt).HasColumnName("UpdatedAt").HasColumnType("timestamptz").HasDefaultValueSql("CURRENT_TIMESTAMP");

        e.HasIndex(x => x.Sku).IsUnique().HasDatabaseName("Products_Sku_key");
        e.HasIndex(x => x.Slug).IsUnique().HasDatabaseName("Products_Slug_key");

        e.HasOne(x => x.Category)
            .WithMany(x => x.Products)
            .HasForeignKey(x => x.CategoryId)
            .HasConstraintName("Products_CategoryId_fkey")
            .OnDelete(DeleteBehavior.Restrict);

        e.HasOne(x => x.Supplier)
            .WithMany(x => x.Products)
            .HasForeignKey(x => x.SupplierId)
            .HasConstraintName("Products_SupplierId_fkey")
            .OnDelete(DeleteBehavior.Restrict);

        e.ToTable(t => t.HasCheckConstraint("Products_Stock_Price_check", "\"Stock\" >= 0 AND \"Price\" >= 0"));

        // GIN index on jsonb Attributes column (product characteristics)
        // jsonb_path_ops is more compact and faster for the @> containment operator
        e.HasIndex(x => x.Attributes)
            .HasDatabaseName("IX_Products_Attributes_gin")
            .HasMethod("gin")
            .HasOperators("jsonb_path_ops");

        // Catalog: filter by category + sort by price ASC (partial: active only)
        e.HasIndex(x => new { x.CategoryId, x.Price })
            .IsDescending(false, false)
            .HasDatabaseName("IX_Products_Catalog_PriceAsc")
            .HasFilter("\"IsActive\" IS TRUE");

        // Catalog: filter by category + sort by price DESC (partial: active only)
        e.HasIndex(x => new { x.CategoryId, x.Price })
            .IsDescending(false, true)
            .HasDatabaseName("IX_Products_Catalog_PriceDesc")
            .HasFilter("\"IsActive\" IS TRUE");

        e.HasIndex(x => x.SupplierId).HasDatabaseName("IX_Products_SupplierId");

        // Catalog: filter by category + sort by date (default date_desc, partial: active only)
        e.HasIndex(x => new { x.CategoryId, x.CreatedAt })
            .IsDescending(false, true)
            .HasDatabaseName("IX_Products_Catalog_CreatedAt")
            .HasFilter("\"IsActive\" IS TRUE");

        // Sort by price without category filter (partial: active only)
        e.HasIndex(x => x.Price)
            .HasDatabaseName("IX_Products_Price")
            .HasFilter("\"IsActive\" IS TRUE");

        // ILIKE '%...%' search on Name / Sku (requires pg_trgm extension)
        e.HasIndex(x => x.Name)
            .HasDatabaseName("IX_Products_Name_trgm")
            .HasMethod("gin")
            .HasOperators("gin_trgm_ops");
        e.HasIndex(x => x.Sku)
            .HasDatabaseName("IX_Products_Sku_trgm")
            .HasMethod("gin")
            .HasOperators("gin_trgm_ops");
    }

    private static void ConfigureProductImages(ModelBuilder b)
    {
        var e = b.Entity<ProductImage>();
        e.ToTable("ProductImages");
        e.HasKey(x => x.Id);
        e.Property(x => x.Id).HasColumnName("Id").HasDefaultValueSql("gen_random_uuid()");
        e.Property(x => x.ProductId).HasColumnName("ProductId");
        e.Property(x => x.Url).HasColumnName("Url").IsRequired();
        e.Property(x => x.Alt).HasColumnName("Alt").HasMaxLength(255);
        e.Property(x => x.SortOrder).HasColumnName("SortOrder").HasDefaultValue(0);

        e.HasOne(x => x.Product)
            .WithMany(x => x.Images)
            .HasForeignKey(x => x.ProductId)
            .HasConstraintName("ProductImages_ProductId_fkey")
            .OnDelete(DeleteBehavior.Cascade);

        e.HasIndex(x => x.ProductId).HasDatabaseName("IX_ProductImages_ProductId");
    }

    private static void ConfigureProductRelated(ModelBuilder b)
    {
        var e = b.Entity<ProductRelated>();
        e.ToTable("ProductRelated");
        e.HasKey(x => new { x.ProductId, x.RelatedProductId });
        e.Property(x => x.ProductId).HasColumnName("ProductId");
        e.Property(x => x.RelatedProductId).HasColumnName("RelatedProductId");

        e.HasOne(x => x.Product)
            .WithMany(x => x.RelatedLinks)
            .HasForeignKey(x => x.ProductId)
            .HasConstraintName("ProductRelated_ProductId_fkey")
            .OnDelete(DeleteBehavior.Cascade);

        e.HasOne(x => x.RelatedProduct)
            .WithMany()
            .HasForeignKey(x => x.RelatedProductId)
            .HasConstraintName("ProductRelated_RelatedProductId_fkey")
            .OnDelete(DeleteBehavior.Cascade);

        e.ToTable(t => t.HasCheckConstraint("ProductRelated_NotSelf_check", "\"ProductId\" <> \"RelatedProductId\""));
    }

    private static void ConfigureCampaigns(ModelBuilder b)
    {
        var e = b.Entity<Campaign>();
        e.ToTable("Campaigns");
        e.HasKey(x => x.Id);
        e.Property(x => x.Id).HasColumnName("Id").HasDefaultValueSql("gen_random_uuid()");
        e.Property(x => x.Name).HasColumnName("Name").HasMaxLength(150).IsRequired();
        e.Property(x => x.Slug).HasColumnName("Slug").HasMaxLength(150).IsRequired();
        e.Property(x => x.StartsAt).HasColumnName("StartsAt").HasColumnType("timestamptz");
        e.Property(x => x.EndsAt).HasColumnName("EndsAt").HasColumnType("timestamptz");
        e.Property(x => x.BannerUrl).HasColumnName("BannerUrl").HasMaxLength(500);
        e.Property(x => x.IsActive).HasColumnName("IsActive").HasDefaultValue(true);

        e.HasIndex(x => x.Slug).IsUnique().HasDatabaseName("Campaigns_Slug_key");

        e.ToTable(t => t.HasCheckConstraint("Campaigns_Period_check", "\"EndsAt\" > \"StartsAt\""));
    }

    private static void ConfigureCampaignProducts(ModelBuilder b)
    {
        var e = b.Entity<CampaignProduct>();
        e.ToTable("CampaignProducts");
        e.HasKey(x => new { x.CampaignId, x.ProductId });
        e.Property(x => x.CampaignId).HasColumnName("CampaignId");
        e.Property(x => x.ProductId).HasColumnName("ProductId");
        e.Property(x => x.PromoPrice).HasColumnName("PromoPrice").HasPrecision(10, 2);

        e.HasOne(x => x.Campaign)
            .WithMany(x => x.Products)
            .HasForeignKey(x => x.CampaignId)
            .HasConstraintName("CampaignProducts_CampaignId_fkey")
            .OnDelete(DeleteBehavior.Cascade);

        e.HasOne(x => x.Product)
            .WithMany(x => x.CampaignLinks)
            .HasForeignKey(x => x.ProductId)
            .HasConstraintName("CampaignProducts_ProductId_fkey")
            .OnDelete(DeleteBehavior.Cascade);

        e.HasIndex(x => x.ProductId).HasDatabaseName("IX_CampaignProducts_ProductId");
    }

    private static void ConfigureOrders(ModelBuilder b)
    {
        var e = b.Entity<Order>();
        e.ToTable("Orders");
        e.HasKey(x => x.Id);
        e.Property(x => x.Id).HasColumnName("Id").HasDefaultValueSql("gen_random_uuid()");
        e.Property(x => x.OrderNumber).HasColumnName("OrderNumber").UseIdentityAlwaysColumn();
        e.Property(x => x.PublicId).HasColumnName("PublicId").HasMaxLength(32).IsRequired();
        e.Property(x => x.CustomerFirstName).HasColumnName("CustomerFirstName").HasMaxLength(100).IsRequired();
        e.Property(x => x.CustomerLastName).HasColumnName("CustomerLastName").HasMaxLength(100).IsRequired();
        e.Property(x => x.CustomerPhone).HasColumnName("CustomerPhone").HasMaxLength(20).IsRequired();
        e.Property(x => x.CustomerEmail).HasColumnName("CustomerEmail").HasMaxLength(150);
        e.Property(x => x.CustomerComment).HasColumnName("CustomerComment");
        e.Property(x => x.DeliveryCityRef).HasColumnName("DeliveryCityRef").HasMaxLength(50);
        e.Property(x => x.DeliveryCityName).HasColumnName("DeliveryCityName").HasMaxLength(150);
        e.Property(x => x.DeliveryWarehouseRef).HasColumnName("DeliveryWarehouseRef").HasMaxLength(50);
        e.Property(x => x.DeliveryWarehouseName).HasColumnName("DeliveryWarehouseName").HasMaxLength(250);
        e.Property(x => x.PaymentMethod).HasColumnName("PaymentMethod").HasColumnType("payment_method").HasDefaultValueSql("'CashOnDelivery'").HasSentinel((PaymentMethod)(-1));
        e.Property(x => x.PaymentProvider).HasColumnName("PaymentProvider").HasMaxLength(20);
        e.Property(x => x.PaymentStatus).HasColumnName("PaymentStatus").HasColumnType("payment_status").HasDefaultValueSql("'Pending'").HasSentinel((PaymentStatus)(-1));
        e.Property(x => x.OrderStatus).HasColumnName("OrderStatus").HasColumnType("order_status").HasDefaultValueSql("'New'").HasSentinel((OrderStatus)(-1));
        e.Property(x => x.ExternalPaymentId).HasColumnName("ExternalPaymentId").HasMaxLength(100);
        e.Property(x => x.TotalPrice).HasColumnName("TotalPrice").HasPrecision(10, 2).IsRequired();
        e.Property(x => x.TotalProfit).HasColumnName("TotalProfit").HasPrecision(10, 2).IsRequired();
        e.Property(x => x.UtmSource).HasColumnName("UtmSource").HasMaxLength(100);
        e.Property(x => x.UtmMedium).HasColumnName("UtmMedium").HasMaxLength(100);
        e.Property(x => x.UtmCampaign).HasColumnName("UtmCampaign").HasMaxLength(100);
        e.Property(x => x.CampaignId).HasColumnName("CampaignId");
        e.Property(x => x.ReferrerId).HasColumnName("ReferrerId");
        e.Property(x => x.ReferralRewardAmount).HasColumnName("ReferralRewardAmount").HasPrecision(10, 2).HasDefaultValue(0m);
        e.Property(x => x.ReferralRewardStatus).HasColumnName("ReferralRewardStatus").HasMaxLength(20).HasConversion<string>().HasDefaultValue(ReferralRewardStatus.None);
        e.Property(x => x.PromoCodeId).HasColumnName("PromoCodeId");
        e.Property(x => x.DiscountAmount).HasColumnName("DiscountAmount").HasPrecision(10, 2).HasDefaultValue(0m);
        e.Property(x => x.Fbp).HasColumnName("Fbp").HasMaxLength(255);
        e.Property(x => x.Fbc).HasColumnName("Fbc").HasMaxLength(500);
        e.Property(x => x.ClientIpAddress).HasColumnName("ClientIpAddress").HasMaxLength(64);
        e.Property(x => x.ClientUserAgent).HasColumnName("ClientUserAgent").HasMaxLength(512);
        e.Property(x => x.EventSourceUrl).HasColumnName("EventSourceUrl").HasMaxLength(1000);
        e.Property(x => x.MetaPurchaseSent).HasColumnName("MetaPurchaseSent").HasDefaultValue(false).IsRequired();
        e.Property(x => x.AdminComment).HasColumnName("AdminComment");
        e.Property(x => x.CreatedAt).HasColumnName("CreatedAt").HasColumnType("timestamptz").HasDefaultValueSql("CURRENT_TIMESTAMP");
        e.Property(x => x.UpdatedAt).HasColumnName("UpdatedAt").HasColumnType("timestamptz").HasDefaultValueSql("CURRENT_TIMESTAMP");

        e.HasIndex(x => x.ReferrerId).HasDatabaseName("IX_Orders_ReferrerId");
        e.HasIndex(x => x.PromoCodeId).HasDatabaseName("IX_Orders_PromoCodeId");
        e.HasIndex(x => new { x.ReferrerId, x.ReferralRewardStatus }).HasDatabaseName("IX_Orders_Referrer_RewardStatus");
        e.HasIndex(x => x.PublicId).IsUnique().HasDatabaseName("Orders_PublicId_key");
        e.HasIndex(x => x.OrderNumber).IsUnique().HasDatabaseName("Orders_OrderNumber_key");
        e.HasIndex(x => x.CustomerPhone).HasDatabaseName("IX_Orders_CustomerPhone");
        e.HasIndex(x => x.CreatedAt).HasDatabaseName("IX_Orders_CreatedAt").IsDescending();
        e.HasIndex(x => x.OrderStatus)
            .HasDatabaseName("IX_Orders_Active")
            .HasFilter("\"OrderStatus\" IN ('New','Confirmed','Packed')");
        e.HasIndex(x => x.CampaignId).HasDatabaseName("IX_Orders_CampaignId");
        e.HasIndex(x => x.ExternalPaymentId)
            .IsUnique()
            .HasDatabaseName("IX_Orders_ExternalPaymentId")
            .HasFilter("\"ExternalPaymentId\" IS NOT NULL");

        e.HasOne(x => x.Campaign)
            .WithMany(x => x.Orders)
            .HasForeignKey(x => x.CampaignId)
            .HasConstraintName("Orders_CampaignId_fkey")
            .OnDelete(DeleteBehavior.SetNull);

        e.HasOne(x => x.Referrer)
            .WithMany(x => x.Orders)
            .HasForeignKey(x => x.ReferrerId)
            .HasConstraintName("Orders_ReferrerId_fkey")
            .OnDelete(DeleteBehavior.SetNull);

        e.HasOne(x => x.PromoCode)
            .WithMany(x => x.Orders)
            .HasForeignKey(x => x.PromoCodeId)
            .HasConstraintName("Orders_PromoCodeId_fkey")
            .OnDelete(DeleteBehavior.SetNull);
    }

    private static void ConfigureOrderItems(ModelBuilder b)
    {
        var e = b.Entity<OrderItem>();
        e.ToTable("OrderItems");
        e.HasKey(x => x.Id);
        e.Property(x => x.Id).HasColumnName("Id").HasDefaultValueSql("gen_random_uuid()");
        e.Property(x => x.OrderId).HasColumnName("OrderId");
        e.Property(x => x.ProductId).HasColumnName("ProductId");
        e.Property(x => x.ProductNameSnapshot).HasColumnName("ProductNameSnapshot").HasMaxLength(200).IsRequired();
        e.Property(x => x.Quantity).HasColumnName("Quantity");
        e.Property(x => x.UnitPrice).HasColumnName("UnitPrice").HasPrecision(10, 2).IsRequired();
        e.Property(x => x.UnitDropPrice).HasColumnName("UnitDropPrice").HasPrecision(10, 2).IsRequired();

        e.HasIndex(x => new { x.OrderId, x.ProductId })
            .IsUnique()
            .HasDatabaseName("OrderItems_OrderId_ProductId_key");

        e.HasOne(x => x.Order)
            .WithMany(x => x.Items)
            .HasForeignKey(x => x.OrderId)
            .HasConstraintName("OrderItems_OrderId_fkey")
            .OnDelete(DeleteBehavior.Cascade);

        e.HasOne(x => x.Product)
            .WithMany(x => x.OrderItems)
            .HasForeignKey(x => x.ProductId)
            .HasConstraintName("OrderItems_ProductId_fkey")
            .OnDelete(DeleteBehavior.Restrict);

        e.ToTable(t => t.HasCheckConstraint("OrderItems_Quantity_check", "\"Quantity\" > 0"));

        e.HasIndex(x => x.ProductId).HasDatabaseName("IX_OrderItems_ProductId");
    }

    private static void ConfigureOrderShipments(ModelBuilder b)
    {
        var e = b.Entity<OrderShipment>();
        e.ToTable("OrderShipments");
        e.HasKey(x => x.Id);
        e.Property(x => x.Id).HasColumnName("Id").HasDefaultValueSql("gen_random_uuid()");
        e.Property(x => x.OrderId).HasColumnName("OrderId");
        e.Property(x => x.SupplierId).HasColumnName("SupplierId");
        e.Property(x => x.SupplierOrderRef).HasColumnName("SupplierOrderRef").HasMaxLength(100);
        e.Property(x => x.TrackingNumber).HasColumnName("TrackingNumber").HasMaxLength(20);
        e.Property(x => x.Status).HasColumnName("Status").HasColumnType("shipment_status").HasDefaultValueSql("'Pending'").HasSentinel((ShipmentStatus)(-1));
        e.Property(x => x.AdminComment).HasColumnName("AdminComment");
        e.Property(x => x.CreatedAt).HasColumnName("CreatedAt").HasColumnType("timestamptz").HasDefaultValueSql("CURRENT_TIMESTAMP");
        e.Property(x => x.UpdatedAt).HasColumnName("UpdatedAt").HasColumnType("timestamptz").HasDefaultValueSql("CURRENT_TIMESTAMP");

        e.HasIndex(x => new { x.OrderId, x.SupplierId })
            .IsUnique()
            .HasDatabaseName("OrderShipments_OrderId_SupplierId_key");

        e.HasOne(x => x.Order)
            .WithMany(x => x.Shipments)
            .HasForeignKey(x => x.OrderId)
            .HasConstraintName("OrderShipments_OrderId_fkey")
            .OnDelete(DeleteBehavior.Cascade);

        e.HasOne(x => x.Supplier)
            .WithMany(x => x.Shipments)
            .HasForeignKey(x => x.SupplierId)
            .HasConstraintName("OrderShipments_SupplierId_fkey")
            .OnDelete(DeleteBehavior.Restrict);

        e.HasIndex(x => x.SupplierId).HasDatabaseName("IX_OrderShipments_SupplierId");
    }

    private static void ConfigureAdmins(ModelBuilder b)
    {
        var e = b.Entity<Admin>();
        e.ToTable("Admins");
        e.HasKey(x => x.Id);
        e.Property(x => x.Id).HasColumnName("Id").HasDefaultValueSql("gen_random_uuid()");
        e.Property(x => x.Username).HasColumnName("Username").HasMaxLength(30).IsRequired();
        e.Property(x => x.Name).HasColumnName("Name").HasMaxLength(100).IsRequired();
        e.Property(x => x.Email).HasColumnName("Email").HasMaxLength(150);
        e.Property(x => x.PasswordHash).HasColumnName("PasswordHash").HasMaxLength(255).IsRequired();
        e.Property(x => x.TelegramId).HasColumnName("TelegramId");
        e.Property(x => x.Role).HasColumnName("Role").HasMaxLength(50).HasDefaultValue("Admin");
        e.Property(x => x.PartnerRole).HasColumnName("PartnerRole").HasMaxLength(100);
        e.Property(x => x.FixedSharePercent).HasColumnName("FixedSharePercent").HasPrecision(5, 2);
        e.Property(x => x.IsActive).HasColumnName("IsActive").HasDefaultValue(true);
        e.Property(x => x.CreatedAt).HasColumnName("CreatedAt").HasColumnType("timestamptz").HasDefaultValueSql("CURRENT_TIMESTAMP");
        e.Property(x => x.UpdatedAt).HasColumnName("UpdatedAt").HasColumnType("timestamptz").HasDefaultValueSql("CURRENT_TIMESTAMP");

        e.HasIndex(x => x.Username).IsUnique().HasDatabaseName("Admins_Username_key");
        e.HasIndex(x => x.TelegramId).IsUnique().HasDatabaseName("Admins_TelegramId_key");
    }

    private static void ConfigureOrderStatusHistory(ModelBuilder b)
    {
        var e = b.Entity<OrderStatusHistory>();
        e.ToTable("OrderStatusHistory");
        e.HasKey(x => x.Id);
        e.Property(x => x.Id).HasColumnName("Id").HasDefaultValueSql("gen_random_uuid()");
        e.Property(x => x.OrderId).HasColumnName("OrderId");
        e.Property(x => x.OldStatus).HasColumnName("OldStatus").HasColumnType("order_status");
        e.Property(x => x.NewStatus).HasColumnName("NewStatus").HasColumnType("order_status");
        e.Property(x => x.ChangedByAdminId).HasColumnName("ChangedByAdminId");
        e.Property(x => x.Comment).HasColumnName("Comment");
        e.Property(x => x.CreatedAt).HasColumnName("CreatedAt").HasColumnType("timestamptz").HasDefaultValueSql("CURRENT_TIMESTAMP");

        e.HasOne(x => x.Order)
            .WithMany(x => x.StatusHistory)
            .HasForeignKey(x => x.OrderId)
            .HasConstraintName("OrderStatusHistory_OrderId_fkey")
            .OnDelete(DeleteBehavior.Cascade);

        e.HasOne(x => x.ChangedByAdmin)
            .WithMany(x => x.StatusChanges)
            .HasForeignKey(x => x.ChangedByAdminId)
            .HasConstraintName("OrderStatusHistory_ChangedByAdminId_fkey")
            .OnDelete(DeleteBehavior.SetNull);

        e.HasIndex(x => x.OrderId).HasDatabaseName("IX_OrderStatusHistory_OrderId");
    }

    private static void ConfigurePartnerDeposits(ModelBuilder b)
    {
        var e = b.Entity<PartnerDeposit>();
        e.ToTable("PartnerDeposits");
        e.HasKey(x => x.Id);
        e.Property(x => x.Id).HasColumnName("Id").HasDefaultValueSql("gen_random_uuid()");
        e.Property(x => x.AdminId).HasColumnName("AdminId").IsRequired();
        e.Property(x => x.Amount).HasColumnName("Amount").HasPrecision(12, 2).IsRequired();
        e.Property(x => x.AmountUsd).HasColumnName("AmountUsd").HasPrecision(12, 2).HasDefaultValue(0m);
        e.Property(x => x.ExchangeRate).HasColumnName("ExchangeRate").HasPrecision(8, 4).HasDefaultValue(0m);
        e.Property(x => x.Date).HasColumnName("Date").HasColumnType("timestamptz").IsRequired();
        e.Property(x => x.Note).HasColumnName("Note");
        e.Property(x => x.CreatedAt).HasColumnName("CreatedAt").HasColumnType("timestamptz").HasDefaultValueSql("CURRENT_TIMESTAMP");

        e.HasOne(x => x.Admin)
            .WithMany(x => x.Deposits)
            .HasForeignKey(x => x.AdminId)
            .HasConstraintName("PartnerDeposits_AdminId_fkey")
            .OnDelete(DeleteBehavior.Cascade);

        e.HasIndex(x => x.AdminId).HasDatabaseName("IX_PartnerDeposits_AdminId");
    }

    private static void ConfigureAdSpends(ModelBuilder b)
    {
        var e = b.Entity<AdSpend>();
        e.ToTable("AdSpends");
        e.HasKey(x => x.Id);
        e.Property(x => x.Id).HasColumnName("Id").HasDefaultValueSql("gen_random_uuid()");
        e.Property(x => x.Amount).HasColumnName("Amount").HasPrecision(12, 2).IsRequired();
        e.Property(x => x.AmountUsd).HasColumnName("AmountUsd").HasPrecision(12, 2).HasDefaultValue(0m);
        e.Property(x => x.ExchangeRate).HasColumnName("ExchangeRate").HasPrecision(8, 4).HasDefaultValue(0m);
        e.Property(x => x.Source).HasColumnName("Source").HasMaxLength(100).IsRequired();
        e.Property(x => x.Date).HasColumnName("Date").HasColumnType("timestamptz").IsRequired();
        e.Property(x => x.Note).HasColumnName("Note");
        e.Property(x => x.RecordedByAdminId).HasColumnName("RecordedByAdminId");
        e.Property(x => x.CreatedAt).HasColumnName("CreatedAt").HasColumnType("timestamptz").HasDefaultValueSql("CURRENT_TIMESTAMP");

        e.HasOne(x => x.RecordedByAdmin)
            .WithMany()
            .HasForeignKey(x => x.RecordedByAdminId)
            .HasConstraintName("AdSpends_RecordedByAdminId_fkey")
            .OnDelete(DeleteBehavior.SetNull);
    }

    private static void ConfigureReviews(ModelBuilder b)
    {
        var e = b.Entity<Review>();
        e.ToTable("Reviews");
        e.HasKey(x => x.Id);
        e.Property(x => x.Id).HasColumnName("Id").HasDefaultValueSql("gen_random_uuid()");
        e.Property(x => x.ProductId).HasColumnName("ProductId").IsRequired();
        e.Property(x => x.CategoryId).HasColumnName("CategoryId");
        e.Property(x => x.AuthorName).HasColumnName("AuthorName").HasMaxLength(100).IsRequired();
        e.Property(x => x.Rating).HasColumnName("Rating").IsRequired();
        e.Property(x => x.Comment).HasColumnName("Comment").IsRequired();
        e.Property(x => x.Pros).HasColumnName("Pros").HasMaxLength(500);
        e.Property(x => x.Cons).HasColumnName("Cons").HasMaxLength(500);
        e.Property(x => x.Status).HasColumnName("Status").HasColumnType("review_status").HasDefaultValueSql("'Pending'").HasSentinel((ReviewStatus)(-1));
        e.Property(x => x.AdminComment).HasColumnName("AdminComment").HasMaxLength(1000);
        e.Property(x => x.CreatedAt).HasColumnName("CreatedAt").HasColumnType("timestamptz").HasDefaultValueSql("CURRENT_TIMESTAMP");
        e.Property(x => x.UpdatedAt).HasColumnName("UpdatedAt").HasColumnType("timestamptz").HasDefaultValueSql("CURRENT_TIMESTAMP");

        e.HasOne(x => x.Product)
            .WithMany(x => x.Reviews)
            .HasForeignKey(x => x.ProductId)
            .HasConstraintName("Reviews_ProductId_fkey")
            .OnDelete(DeleteBehavior.Cascade);

        e.HasOne(x => x.Category)
            .WithMany(x => x.Reviews)
            .HasForeignKey(x => x.CategoryId)
            .HasConstraintName("Reviews_CategoryId_fkey")
            .OnDelete(DeleteBehavior.SetNull);

        e.ToTable(t => t.HasCheckConstraint("Reviews_Rating_check", "\"Rating\" >= 1 AND \"Rating\" <= 5"));

        // Partial index for public product reviews (only approved, sorted newest first)
        e.HasIndex(x => new { x.ProductId, x.CreatedAt })
            .IsDescending(false, true)
            .HasDatabaseName("IX_Reviews_ProductId_Approved")
            .HasFilter("\"Status\" = 'Approved'");

        // Partial index for public category reviews (only approved)
        e.HasIndex(x => new { x.CategoryId, x.CreatedAt })
            .IsDescending(false, true)
            .HasDatabaseName("IX_Reviews_CategoryId_Approved")
            .HasFilter("\"Status\" = 'Approved' AND \"CategoryId\" IS NOT NULL");

        // Index for admin moderation queue (by Status and CreatedAt)
        e.HasIndex(x => new { x.Status, x.CreatedAt })
            .IsDescending(false, true)
            .HasDatabaseName("IX_Reviews_Status_CreatedAt");
    }

    private static void ConfigureAdminAuditLogs(ModelBuilder b)
    {
        var e = b.Entity<AdminAuditLog>();
        e.ToTable("AdminAuditLogs");
        e.HasKey(x => x.Id);
        e.Property(x => x.Id).HasColumnName("Id").HasDefaultValueSql("gen_random_uuid()");
        e.Property(x => x.AdminUsername).HasColumnName("AdminUsername").HasMaxLength(30).IsRequired();
        e.Property(x => x.Action).HasColumnName("Action").HasMaxLength(50).IsRequired();
        e.Property(x => x.EntityType).HasColumnName("EntityType").HasMaxLength(50).IsRequired();
        e.Property(x => x.EntityId).HasColumnName("EntityId").HasMaxLength(100).IsRequired();
        e.Property(x => x.Details).HasColumnName("Details").HasColumnType("jsonb").HasDefaultValueSql("'{}'::jsonb").IsRequired();
        e.Property(x => x.CreatedAt).HasColumnName("CreatedAt").HasColumnType("timestamptz").HasDefaultValueSql("CURRENT_TIMESTAMP");

        e.HasIndex(x => x.CreatedAt)
            .IsDescending()
            .HasDatabaseName("IX_AdminAuditLogs_CreatedAt");
        e.HasIndex(x => new { x.AdminUsername, x.CreatedAt })
            .IsDescending(false, true)
            .HasDatabaseName("IX_AdminAuditLogs_AdminUsername_CreatedAt");
        e.HasIndex(x => new { x.EntityType, x.EntityId, x.CreatedAt })
            .IsDescending(false, false, true)
            .HasDatabaseName("IX_AdminAuditLogs_Entity_CreatedAt");
        e.HasIndex(x => new { x.Action, x.CreatedAt })
            .IsDescending(false, true)
            .HasDatabaseName("IX_AdminAuditLogs_Action_CreatedAt");
    }

    public override int SaveChanges()
    {
        StampUpdatedAt();
        return base.SaveChanges();
    }

    public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        StampUpdatedAt();
        return base.SaveChangesAsync(cancellationToken);
    }

    private void StampUpdatedAt()
    {
        foreach (var entry in ChangeTracker.Entries<ITrackableEntity>())
            entry.Entity.UpdatedAt = DateTime.UtcNow;
    }
}
