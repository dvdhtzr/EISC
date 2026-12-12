using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace EI.Data;

public sealed class EiscDesignTimeFactory :
    IDesignTimeDbContextFactory<EiscDbContext>
{
    public EiscDbContext CreateDbContext(string[] args)
    {
        var options =
            new DbContextOptionsBuilder<EiscDbContext>()
                .UseNpgsql(
                    "Host=127.0.0.1;Port=1;Database=eisc_design_only")
                .Options;

        return new EiscDbContext(
            options, "DESIGN-TIME-ONLY");
    }
}
