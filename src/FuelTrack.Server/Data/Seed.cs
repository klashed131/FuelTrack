using FuelTrack.Core.Domain;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace FuelTrack.Server.Data;

public static class Seed
{
    public static async Task RunAsync(AppDbContext db, IConfiguration config, IPasswordHasher<Employee> hasher)
    {
        if (!await db.Employees.AnyAsync())
        {
            var admin = new Employee
            {
                EmployeeNo = config["Seed:AdminEmployeeNo"] ?? "admin",
                FullName = "System Administrator",
                Role = UserRole.Admin,
                MustChangePassword = true
            };
            admin.PasswordHash = hasher.HashPassword(admin, config["Seed:AdminPassword"] ?? "ChangeMe!123");
            db.Employees.Add(admin);
        }

        // The built-in admin account is the developer (super user); other admins don't see system settings.
        if (!await db.Employees.AnyAsync(e => e.Role == UserRole.Developer))
        {
            var no = config["Seed:AdminEmployeeNo"] ?? "admin";
            var sys = await db.Employees.FirstOrDefaultAsync(e => e.EmployeeNo == no);
            if (sys is not null) { sys.Role = UserRole.Developer; await db.SaveChangesAsync(); }
        }

        // Official UAE prices (AED/litre) — the background service adds new months automatically.
        var known = new (int y, int m, decimal e91, decimal s95, decimal s98, decimal diesel)[]
        {
            (2026, 11, 3.97m, 4.04m, 4.16m, 4.75m),
            (2026, 12, 3.09m, 3.16m, 3.28m, 4.24m),
        };
        foreach (var k in known)
        {
            var month = new DateOnly(k.y, k.m, 1);
            if (await db.FuelPrices.AnyAsync(p => p.Month == month)) continue;
            db.FuelPrices.AddRange(
                new FuelPrice { Month = month, Grade = FuelGrade.EPlus91, PriceAed = k.e91, Source = PriceSource.Seed },
                new FuelPrice { Month = month, Grade = FuelGrade.Special95, PriceAed = k.s95, Source = PriceSource.Seed },
                new FuelPrice { Month = month, Grade = FuelGrade.Super98, PriceAed = k.s98, Source = PriceSource.Seed },
                new FuelPrice { Month = month, Grade = FuelGrade.Diesel, PriceAed = k.diesel, Source = PriceSource.Seed });
        }

        await db.SaveChangesAsync();
    }
}
