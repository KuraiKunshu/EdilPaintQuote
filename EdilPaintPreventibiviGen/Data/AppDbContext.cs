using EdilPaintPreventibiviGen.Data.Entities;
using EdilPaintPreventibiviGen.Models;
using Microsoft.EntityFrameworkCore;

namespace EdilPaintPreventibiviGen.Data;

public class AppDbContext : DbContext
{
    public DbSet<CustomerEntity> Customers => Set<CustomerEntity>();
    public DbSet<EmployeeEntity> Employees => Set<EmployeeEntity>();
    public DbSet<WorkScheduleSettingsEntity> WorkScheduleSettings => Set<WorkScheduleSettingsEntity>();
    public DbSet<AutomaticMaterialSettingsEntity> AutomaticMaterialSettings => Set<AutomaticMaterialSettingsEntity>();
    public DbSet<WorkScheduleEntryEntity> WorkScheduleEntries => Set<WorkScheduleEntryEntity>();
    public DbSet<WorkScheduleAssignmentEntity> WorkScheduleAssignments => Set<WorkScheduleAssignmentEntity>();
    public DbSet<CompanySettingsEntity> CompanySettings => Set<CompanySettingsEntity>();
    public DbSet<LaborCatalogEntity> LaborCatalog => Set<LaborCatalogEntity>();
    public DbSet<PersonalMaterialEntity> PersonalMaterials => Set<PersonalMaterialEntity>();
    public DbSet<QuoteEntity> Quotes => Set<QuoteEntity>();
    public DbSet<QuoteMaterialEntity> QuoteMaterials => Set<QuoteMaterialEntity>();
    public DbSet<QuoteLaborEntity> QuoteLabors => Set<QuoteLaborEntity>();
    public DbSet<QuoteAttachmentEntity> QuoteAttachments => Set<QuoteAttachmentEntity>();
    public DbSet<TrelloCard> TrelloCards => Set<TrelloCard>();
    public DbSet<TrelloPhoto> TrelloPhotos => Set<TrelloPhoto>();
    public DbSet<TrelloPhotoRequest> TrelloPhotoRequests => Set<TrelloPhotoRequest>();

    public AppDbContext(DbContextOptions<AppDbContext> options)
        : base(options)
    {
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.Entity<TrelloPhoto>(entity =>
        {
            entity.ToTable("TrelloPhotos");
            entity.HasKey(x => new { x.CardId, x.AttachmentId });
            entity.Property(x => x.CardId).HasMaxLength(64).IsRequired();
            entity.Property(x => x.AttachmentId).HasMaxLength(64).IsRequired();
            entity.Property(x => x.FileName).IsRequired();
            entity.Property(x => x.ContentType).HasMaxLength(100).IsRequired();
            entity.Property(x => x.ContentBase64).IsRequired();
            entity.Property(x => x.SourceUrl).IsRequired();
        });

        modelBuilder.Entity<TrelloPhotoRequest>(entity =>
        {
            entity.ToTable("TrelloPhotoRequests");
            entity.HasKey(x => x.CardId);
            entity.Property(x => x.CardId).HasMaxLength(64).ValueGeneratedNever();
            entity.Property(x => x.Status).HasMaxLength(20).IsRequired();
            entity.Property(x => x.Error).IsRequired();
            entity.Property(x => x.ExpectedAttachmentIdsJson).IsRequired();
            entity.Property(x => x.DispatchToken).HasMaxLength(64).IsRequired();
            entity.HasIndex(x => new { x.Status, x.RequestedAtUtc });
        });

        modelBuilder.Entity<TrelloCard>(entity =>
        {
            entity.ToTable("TrelloCards");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).HasMaxLength(64).ValueGeneratedNever();
            entity.Property(x => x.BoardId).HasMaxLength(64).IsRequired();
            entity.Property(x => x.ListId).HasMaxLength(64).IsRequired();
            entity.HasIndex(x => x.BoardId);
            entity.Property(x => x.BoardName).IsRequired();
            entity.Property(x => x.ListName).IsRequired();
            entity.Property(x => x.Name).IsRequired();
            entity.Property(x => x.Description).IsRequired();
            entity.Property(x => x.Url).IsRequired();
            entity.Property(x => x.PayloadJson).IsRequired();
        });

        modelBuilder.Entity<AutomaticMaterialSettingsEntity>(entity =>
        {
            entity.ToTable("AutomaticMaterialSettings");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).ValueGeneratedNever();
            entity.Property(x => x.Revision).IsConcurrencyToken();
            entity.Property(x => x.SettingsJson).IsRequired();
        });

        modelBuilder.Entity<WorkScheduleSettingsEntity>(entity =>
        {
            entity.ToTable("WorkScheduleSettings");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).ValueGeneratedNever();
            entity.Property(x => x.Revision).IsConcurrencyToken();
            entity.Property(x => x.InterventionMessageTemplate).IsRequired().HasDefaultValue(string.Empty);
        });

        modelBuilder.Entity<WorkScheduleEntryEntity>(entity =>
        {
            entity.ToTable("WorkScheduleEntries");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).ValueGeneratedNever();
            entity.Property(x => x.Date).HasColumnType("date");
            entity.Property(x => x.AbsenceReason).HasMaxLength(250).IsRequired();
            entity.Property(x => x.Notes).IsRequired();
            entity.Property(x => x.Revision).IsConcurrencyToken();
            entity.HasIndex(x => x.Date);
            entity.HasIndex(x => x.QuoteId);
            entity.HasOne(x => x.Quote).WithMany().HasForeignKey(x => x.QuoteId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<WorkScheduleAssignmentEntity>(entity =>
        {
            entity.ToTable("WorkScheduleAssignments");
            entity.HasKey(x => new { x.EntryId, x.EmployeeId });
            entity.HasIndex(x => x.EmployeeId);
            entity.HasOne(x => x.Entry).WithMany(x => x.Assignments).HasForeignKey(x => x.EntryId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(x => x.Employee).WithMany().HasForeignKey(x => x.EmployeeId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<EmployeeEntity>(entity =>
        {
            entity.ToTable("Employees");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).ValueGeneratedNever();
            entity.Property(x => x.FirstName).HasMaxLength(EmployeeSettingsModel.MaxNameLength).IsRequired();
            entity.Property(x => x.LastName).HasMaxLength(EmployeeSettingsModel.MaxNameLength).IsRequired();
            entity.Property(x => x.Abbreviation).HasMaxLength(EmployeeSettingsModel.MaxAbbreviationLength).HasDefaultValue("").IsRequired();
            entity.HasIndex(x => x.Abbreviation).IsUnique().HasFilter(Database.IsNpgsql()
                ? "\"IsDeleted\" = false AND \"Abbreviation\" <> ''"
                : "[IsDeleted] = 0 AND [Abbreviation] <> N''");
            entity.Property(x => x.Revision).IsConcurrencyToken();
        });

        modelBuilder.Entity<CustomerEntity>(entity =>
        {
            entity.ToTable("Customers");
            entity.HasKey(x => x.Id);
            entity.HasIndex(x => x.SyncId).IsUnique();
            entity.Property(x => x.LastModifiedUtc).IsConcurrencyToken();

            entity.Property(x => x.Id).ValueGeneratedOnAdd();
            entity.Property(x => x.SyncId).IsRequired();
            entity.Property(x => x.BusinessName).HasMaxLength(250).IsRequired();
            entity.Property(x => x.Address).HasMaxLength(500);
            entity.Property(x => x.Email).HasMaxLength(250);
            entity.Property(x => x.Phone).HasMaxLength(100);
            entity.Property(x => x.PreferredVatType).HasMaxLength(50).HasDefaultValue("").IsRequired();
        });

        modelBuilder.Entity<CompanySettingsEntity>(entity =>
        {
            entity.ToTable("CompanySettings");
            entity.HasKey(x => x.Id);

            entity.Property(x => x.Id).ValueGeneratedOnAdd();
            entity.Property(x => x.Nome).HasMaxLength(250);
            entity.Property(x => x.Indirizzo).HasMaxLength(500);
            entity.Property(x => x.Piva).HasMaxLength(50);
            entity.Property(x => x.Email).HasMaxLength(250);
            entity.Property(x => x.SelectedLogo).HasMaxLength(500);
            entity.Property(x => x.PaymentTerms).HasColumnName("TerminiPagamento");
        });

        modelBuilder.Entity<LaborCatalogEntity>(entity =>
        {
            entity.Property(x => x.UnitOfMeasure).HasMaxLength(16).HasDefaultValue("pz").IsRequired();
            entity.ToTable("LaborCatalog");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.ExcludeFromWorkSheet).HasDefaultValue(false);

            entity.Property(x => x.Id).ValueGeneratedOnAdd();
            entity.Property(x => x.Name).HasMaxLength(250).IsRequired();
        });

        modelBuilder.Entity<PersonalMaterialEntity>(entity =>
        {
            entity.Property(x => x.UnitOfMeasure).HasMaxLength(16).HasDefaultValue("pz").IsRequired();
            entity.ToTable("PersonalMaterials");
            entity.HasKey(x => x.Id);

            entity.Property(x => x.Id).ValueGeneratedOnAdd();
            entity.Property(x => x.Name).HasMaxLength(250).IsRequired();
        });

        modelBuilder.Entity<QuoteEntity>(entity =>
        {
            entity.ToTable("Quotes");
            entity.HasKey(x => x.Id);
            entity.HasQueryFilter(x => !x.IsDeleted);
            
            entity.Property(x => x.Id).ValueGeneratedOnAdd();
            entity.HasIndex(x => x.QuoteNumber).IsUnique();
            entity.HasIndex(x => x.Date);

            entity.Property(x => x.QuoteNumber).HasMaxLength(50).IsRequired();
            entity.Property(x => x.Revision).IsConcurrencyToken();
            entity.Property(x => x.SiteName).HasMaxLength(250).IsRequired();
            entity.Property(x => x.TrelloCardId).HasMaxLength(64).HasDefaultValue("").IsRequired();
            entity.Property(x => x.TrelloCardSnapshotJson).HasDefaultValue("").IsRequired();
            entity.Property(x => x.BillingCustomerName).HasMaxLength(250).IsRequired();
            entity.Property(x => x.PdfPath).HasMaxLength(1000);
            entity.Property(x => x.IvaType).HasMaxLength(50).IsRequired();
            entity.Property(x => x.CreatedByDevice).HasMaxLength(120);
            entity.Property(x => x.LastModifiedByDevice).HasMaxLength(120);
            entity.Property(x => x.SentMethod).HasMaxLength(80);
            entity.Property(x => x.SentRecipient).HasMaxLength(250);
            entity.Property(x => x.SentByDevice).HasMaxLength(120);
            entity.Property(x => x.LastReminderByDevice).HasMaxLength(120);
            entity.Property(x => x.SupplierName).HasMaxLength(250);
            entity.Property(x => x.MaterialStatus).HasMaxLength(120);
            entity.Property(x => x.MaterialOrderNotes).IsRequired().HasDefaultValue(string.Empty);

            entity.HasOne(x => x.Customer)
                .WithMany(x => x.QuotesAsCustomer)
                .HasForeignKey(x => x.CustomerId)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(x => x.ReferenceCustomer)
                .WithMany(x => x.QuotesAsReference)
                .HasForeignKey(x => x.ReferenceCustomerId)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(x => x.BillingCustomer)
                .WithMany(x => x.QuotesAsBillingCustomer)
                .HasForeignKey(x => x.BillingCustomerId)
                .OnDelete(DeleteBehavior.Restrict);

        });

        modelBuilder.Entity<QuoteMaterialEntity>(entity =>
        {
            entity.Property(x => x.UnitOfMeasure).HasMaxLength(16).HasDefaultValue("pz").IsRequired();
            entity.Property(x => x.Quantity).HasPrecision(QuantityValue.Precision, QuantityValue.Scale);
            entity.ToTable("QuoteMaterials");
            entity.HasKey(x => x.Id);

            entity.Property(x => x.Id).ValueGeneratedOnAdd();
            entity.Property(x => x.CatalogItemId).HasDefaultValue(0);
            entity.Property(x => x.Name).HasMaxLength(250).IsRequired();

            entity.HasOne(x => x.Quote)
                .WithMany(x => x.Materials)
                .HasForeignKey(x => x.QuoteId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<QuoteLaborEntity>(entity =>
        {
            entity.Property(x => x.UnitOfMeasure).HasMaxLength(16).HasDefaultValue("pz").IsRequired();
            entity.Property(x => x.Quantity).HasPrecision(QuantityValue.Precision, QuantityValue.Scale);
            entity.ToTable("QuoteLabors");
            entity.HasKey(x => x.Id);

            entity.Property(x => x.Id).ValueGeneratedOnAdd();
            entity.Property(x => x.CatalogItemId).HasDefaultValue(0);
            entity.Property(x => x.Name).HasMaxLength(250).IsRequired();

            entity.HasOne(x => x.Quote)
                .WithMany(x => x.Labors)
                .HasForeignKey(x => x.QuoteId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<QuoteAttachmentEntity>(entity =>
        {
            entity.ToTable("QuoteAttachments");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).ValueGeneratedOnAdd();
            entity.Property(x => x.FileName).HasMaxLength(500).IsRequired();
            entity.Property(x => x.ContentType).HasMaxLength(150).IsRequired();
            entity.Property(x => x.Content).IsRequired();
            entity.HasOne(x => x.Quote)
                .WithMany(x => x.Attachments)
                .HasForeignKey(x => x.QuoteId)
                .OnDelete(DeleteBehavior.Cascade);
        });

    }
}
