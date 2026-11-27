using Azure.Core;
using Azure.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Npgsql;
using Phuoc_AI.Core.Configuration;
using Phuoc_AI.Models;

namespace Phuoc_AI.Core.AppContext
{
    public class AppDbContext : DbContext
    {
        public AppDbContext(
            DbContextOptions<AppDbContext> options)
            : base(options)
        {
        }

        public DbSet<Memory> Memories => Set<Memory>();

        // Scope for Azure Database for PostgreSQL Microsoft Entra tokens.
        private static readonly TokenRequestContext EntraScope =
            new(["https://ossrdbms-aad.database.windows.net/.default"]);

        /// <summary>
        /// Uses the password from the connection string if it has one; otherwise signs in with
        /// a Microsoft Entra access token, refreshed before it expires (tokens last about an hour).
        /// <paramref name="entraTenantId"/> must be the tenant the server belongs to when it differs
        /// from the Azure CLI's default tenant.
        /// </summary>
        public static void Configure(DbContextOptionsBuilder optionsBuilder, string connectionString, string? entraTenantId = null)
        {
            var useEntra = string.IsNullOrEmpty(new NpgsqlConnectionStringBuilder(connectionString).Password);

            optionsBuilder.UseNpgsql(connectionString, o =>
            {
                o.UseVector();

                if (useEntra)
                {
                    // Azure CLI first (matches `az login`), then the usual Visual Studio / managed identity chain.
                    TokenCredential credential = new ChainedTokenCredential(
                        new AzureCliCredential(new AzureCliCredentialOptions { TenantId = entraTenantId }),
                        new DefaultAzureCredential(new DefaultAzureCredentialOptions { TenantId = entraTenantId }));

                    o.ConfigureDataSource(ds => ds.UsePeriodicPasswordProvider(
                        async (_, ct) => (await credential.GetTokenAsync(EntraScope, ct)).Token,
                        successRefreshInterval: TimeSpan.FromMinutes(45),
                        failureRefreshInterval: TimeSpan.FromSeconds(10)));
                }
            });
        }

        protected override void OnModelCreating(
            ModelBuilder modelBuilder)
        {
            modelBuilder.HasPostgresExtension("vector");

            var memory = modelBuilder.Entity<Memory>();

            memory.Property(x => x.Embedding)
                .HasColumnType("vector(1536)");

            memory.HasIndex(x => x.Source);
        }
    }

    /// <summary>Lets `dotnet ef` create the context with the connection string from appsettings.json.</summary>
    public class AppDbContextFactory : IDesignTimeDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext(string[] args)
        {
            var config = AppConfig.Load();
            var builder = new DbContextOptionsBuilder<AppDbContext>();
            AppDbContext.Configure(builder, config.Required("ConnectionStrings:Default"), config["Database:EntraTenantId"]);
            return new AppDbContext(builder.Options);
        }
    }
}
