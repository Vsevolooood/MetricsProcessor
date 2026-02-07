using Microsoft.EntityFrameworkCore;
using MetricsProcessor.Entities;

namespace MetricsProcessor.Data
{
    public class AppDbContext : DbContext
    {
        public AppDbContext(DbContextOptions<AppDbContext> options) : base(options)
        {
        }

        public DbSet<DataValue> Values { get; set; }
        public DbSet<ProcessingResult> Results { get; set; }

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);

            // Конфигурация для TimescaleDB
            modelBuilder.Entity<DataValue>(entity =>
            {
                entity.HasKey(e => e.Id);
                entity.HasIndex(e => e.Date);
                entity.HasIndex(e => e.FileName);
                entity.Property(e => e.FileName).IsRequired();

                // Для временных рядов в TimescaleDB
                entity.ToTable("Values", tb => tb.HasComment("Таблица с исходными значениями"));
            });

            modelBuilder.Entity<ProcessingResult>(entity =>
            {
                entity.HasKey(e => e.Id);
                entity.HasIndex(e => e.FileName);
                entity.HasIndex(e => e.MinDate);
                entity.HasIndex(e => e.ProcessedAt);

                entity.ToTable("Results", tb => tb.HasComment("Таблица с интегральными результатами"));
            });
        }
    }
}