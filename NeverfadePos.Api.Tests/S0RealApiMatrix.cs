using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Configuration;
using NeverfadePos.Api.Data;
using NeverfadePos.Api.Entities;
using Npgsql;
using Xunit;
using Xunit.Abstractions;

namespace NeverfadePos.Api.Tests;

// Real PostgreSQL, real app routes; explicitly opt-in, no production credentials.
public sealed class S0PostgresFactAttribute : TheoryAttribute
{
    public S0PostgresFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("NF_S0_TEST_DB")))
            Skip = "Requires the job-local Woodpecker PostgreSQL fixture.";
    }
}
public sealed class S0RealApiMatrix(ITestOutputHelper output)
{
    private static string SafeConnection()
    {
        var c = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("NF_S0_TEST_DB"));
        // Woodpecker service DNS or an explicitly opted-in disposable hosted-CI
        // loopback port. Never allow a standard host or application database.
        var hostedFixture = Environment.GetEnvironmentVariable("CI") == "true" &&
            Environment.GetEnvironmentVariable("NF_S0_HOSTED_FIXTURE") == "1" &&
            c.Host == "127.0.0.1" && c.Port > 1024 && c.Port != 5432 &&
            c.Password == "ci-fixture-only-not-a-secret";
        if ((c.Host != "s0-postgres" && !hostedFixture) || c.Database != "neverfade_s0_ci" ||
            c.Username != "nf_s0_ci" || c.Pooling ||
            (!string.IsNullOrEmpty(c.SearchPath) && c.SearchPath != "public"))
            throw new InvalidOperationException("Refusing connection outside the CI-only fixture.");
        return c.ConnectionString;
    }
    private sealed class Factory(string conn) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder b)
        {
            b.UseEnvironment("Production");
            var settings = new Dictionary<string,string?> {
                ["ConnectionStrings:DefaultConnection"] = conn,
                ["Jwt:Key"] = "s0-isolated-test-signing-key-never-for-live-12345",
                ["Jwt:Issuer"] = "S0.Test", ["Jwt:Audience"] = "S0.Test.Client",
                ["PlatformJwt:Key"] = "s0-isolated-platform-test-key-never-for-live-12345",
                ["PlatformJwt:Issuer"] = "S0.Platform", ["PlatformJwt:Audience"] = "S0.Platform.Client",
                ["Cors:AllowedOrigins"] = "https://localhost",
                ["Mfa:EncryptionKey"] = Convert.ToBase64String(new byte[32]),
                ["Payments:Mode"] = "Disabled", ["Bootstrap:Enabled"] = "false",
                ["SalonCheckout:Ready"] = "false", ["SalonCheckout:EnabledTenantIds"] = "",
                ["Gowa:Enabled"] = "false", ["Gowa:WorkerEnabled"] = "false", ["Gowa:WebhookEnabled"] = "false",
                ["PlatformBootstrap:Enabled"] = "false"
            };
            foreach (var p in settings) b.UseSetting(p.Key,p.Value);
            b.ConfigureAppConfiguration((_,c)=>c.AddInMemoryCollection(settings));
        }
    }
    private async Task<JsonElement> Call(HttpClient c, string method, string path, object? body=null, HttpStatusCode expected=HttpStatusCode.OK)
    {
        using var req = new HttpRequestMessage(new HttpMethod(method),path);
        if(body is not null) req.Content=JsonContent.Create(body);
        using var res=await c.SendAsync(req);
        var raw=await res.Content.ReadAsStringAsync();
        output.WriteLine($"{method} {path}: {(int)res.StatusCode} (expected {(int)expected})");
        Assert.True(res.StatusCode==expected, $"{method} {path}: {(int)res.StatusCode} expected {(int)expected}" + (res.IsSuccessStatusCode || path.Contains("login") ? "" : " "+raw[..Math.Min(raw.Length,300)]));
        return string.IsNullOrWhiteSpace(raw) ? default : JsonDocument.Parse(raw).RootElement.Clone();
    }
    private static Guid Id(JsonElement x)=>x.GetProperty("id").GetGuid();
    private async Task Login(HttpClient c,string path,string username,string password)
    {
        var x=await Call(c,"POST",path,new {username,password});
        c.DefaultRequestHeaders.Authorization=new AuthenticationHeaderValue("Bearer",x.GetProperty("token").GetString());
    }
    // A second disposable job-local database; never run downgrade against live data.
    [S0PostgresFact]
    [InlineData("20261130121140_S1PrivilegedPriceOverride")]
    public async Task MigrationRehearsal(string productionSourceBaseline)
    {
        var connection = new NpgsqlConnectionStringBuilder(SafeConnection()) { Database = "neverfade_migration_ci" };
        var options = new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connection.ConnectionString).Options;
        await using var db = new AppDbContext(options);
        var migrator = db.GetService<IMigrator>();
        Assert.False(db.Database.HasPendingModelChanges());
        var candidate = db.Database.GetMigrations().ToArray();
        Assert.Contains(productionSourceBaseline, candidate);
        await migrator.MigrateAsync(productionSourceBaseline);
        Assert.Equal(productionSourceBaseline, (await db.Database.GetAppliedMigrationsAsync()).Last());

        var marker = "migration-fixture-" + Guid.NewGuid().ToString("N");
        db.PlatformUsers.Add(new PlatformUser {
            Nama = "Synthetic migration marker", Username = marker,
            PasswordHash = BCrypt.Net.BCrypt.HashPassword(Guid.NewGuid().ToString("N")), Role = "superadmin", Active = true
        });
        await db.SaveChangesAsync();
        await migrator.MigrateAsync();
        Assert.Equal(candidate, (await db.Database.GetAppliedMigrationsAsync()).ToArray());
        Assert.True(await db.PlatformUsers.AnyAsync(x => x.Username == marker));
        await migrator.MigrateAsync(productionSourceBaseline);
        Assert.Equal(productionSourceBaseline, (await db.Database.GetAppliedMigrationsAsync()).Last());
        Assert.True(await db.PlatformUsers.AnyAsync(x => x.Username == marker));
        await migrator.MigrateAsync();
        Assert.Equal(candidate, (await db.Database.GetAppliedMigrationsAsync()).ToArray());
        Assert.True(await db.PlatformUsers.AnyAsync(x => x.Username == marker));
        // Export the exact tested EF migration sequence; deploy with psql --single-transaction
        // only after an isolated production-equivalent restore rehearsal verifies this script.
        var migrationSqlPath = Environment.GetEnvironmentVariable("NF_S10_MIGRATION_SQL");
        if (!string.IsNullOrWhiteSpace(migrationSqlPath))
        {
            Assert.True(Path.IsPathFullyQualified(migrationSqlPath));
            var sql = migrator.GenerateScript(productionSourceBaseline, candidate.Last(),
                MigrationsSqlGenerationOptions.NoTransactions);
            Assert.Contains(candidate[^1], sql);
            Directory.CreateDirectory(Path.GetDirectoryName(migrationSqlPath)!);
            await File.WriteAllTextAsync(migrationSqlPath, sql);
            await File.WriteAllLinesAsync(migrationSqlPath + ".history.txt", candidate);
        }
        output.WriteLine("S2 source migration baseline -> candidate -> S2 -> candidate passed on disposable synthetic database.");
    }

    [S0PostgresFact]
    [InlineData("general_retail")]
    [InlineData("fashion_retail")]
    [InlineData("food_beverage")]
    [InlineData("laundry")]
    [InlineData("salon_barbershop")]
    public async Task ExistingFlow(string mode)
    {
        string conn=SafeConnection();
        var suffix=Guid.NewGuid().ToString("N")[..10];
        string password="Fixture-"+Guid.NewGuid().ToString("N")+"!";
        var options=new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(conn).Options;
        await using(var db=new AppDbContext(options))
        {
            Assert.False(db.Database.HasPendingModelChanges(), "EF snapshot does not match the candidate runtime model.");
            await db.Database.MigrateAsync();
            db.PlatformUsers.Add(new PlatformUser { Nama="S0 synthetic admin",Username="s0-platform-"+suffix,
                PasswordHash=BCrypt.Net.BCrypt.HashPassword(password),Role="superadmin",Active=true});
            await db.SaveChangesAsync();
        }
        await using var factory=new Factory(conn);
        using var platform=factory.CreateClient(new WebApplicationFactoryClientOptions{BaseAddress=new Uri("https://localhost")});
        using var owner=factory.CreateClient(new WebApplicationFactoryClientOptions{BaseAddress=new Uri("https://localhost")});
        using var cashier=factory.CreateClient(new WebApplicationFactoryClientOptions{BaseAddress=new Uri("https://localhost")});
        using var admin=factory.CreateClient(new WebApplicationFactoryClientOptions{BaseAddress=new Uri("https://localhost")});
        await Login(platform,"/api/platform/auth/login","s0-platform-"+suffix,password);
        var tenant=await Call(platform,"POST","/api/platform/tenants",new {
            namaToko="S0 Synthetic "+mode+" "+suffix,businessType=mode,mode="live",timeZoneId="Asia/Jakarta",
            owner=new {nama="Synthetic owner",username="s0-owner-"+suffix,password}
        });
        await Call(owner,"GET","/api/tenant/context",expected:HttpStatusCode.Unauthorized);
        await Login(owner,"/api/auth/login","s0-owner-"+suffix,password);
        var ctx=await Call(owner,"GET","/api/tenant/context");
        Assert.Contains(mode,ctx.GetRawText());
        var outlets=await Call(owner,"GET","/api/outlets");
        var main=Id(Assert.Single(outlets.EnumerateArray()));
        var branch=Id(await Call(owner,"POST","/api/outlets",new {code="B",name="S0 second outlet",address="",phone="",isDefault=false}));
        var cashierId=Id(await Call(owner,"POST","/api/users",new {nama="Synthetic cashier",username="s0-cashier-"+suffix,password,role="kasir"}));
        await Call(owner,"POST","/api/users",new {nama="Synthetic supervisor equivalent",username="s0-admin-"+suffix,password,role="admin"});
        await Call(owner,"PUT",$"/api/users/{cashierId}/outlets",new {outletIds=new[]{main}});
        await Login(cashier,"/api/auth/login","s0-cashier-"+suffix,password);
        await Login(admin,"/api/auth/login","s0-admin-"+suffix,password);
        Assert.Single((await Call(cashier,"GET","/api/outlets")).EnumerateArray());
        cashier.DefaultRequestHeaders.Add("X-Outlet-Id",branch.ToString());
        await Call(cashier,"GET","/api/transactions",expected:HttpStatusCode.Forbidden);
        cashier.DefaultRequestHeaders.Remove("X-Outlet-Id");
        cashier.DefaultRequestHeaders.Add("X-Outlet-Id",main.ToString());
        owner.DefaultRequestHeaders.Add("X-Outlet-Id",main.ToString());
        await Call(admin,"GET","/api/tenant/context");
        await Call(cashier,"GET","/api/laporan/summary",expected:HttpStatusCode.Forbidden);
        bool service=mode is "laundry" or "salon_barbershop";
        var product=await Call(owner,"POST","/api/products",new {
            kode="S0-"+suffix,barcode="S0-"+suffix,nama="S0 item "+suffix,kategori="S0 fixture",
            hargaModal=service?0:5000,hargaJual=10000,stok=service || mode=="fashion_retail" ? 0 : 10,supplier="",satuan=service?"kg":"pcs",
            deskripsi="synthetic",type=service?ProductTypes.Service:ProductTypes.Goods,tracksStock=!service,quantityPrecision=service?2:0
        });
        var productId=Id(product);
        var customer=Id(await Call(owner,"POST","/api/customers",new {nama="S0 customer",hp="08000000000",email="fixture@example.invalid",alamat=""}));
        var list=await Call(cashier,"GET","/api/products");
        Assert.Contains(productId.ToString(),list.GetRawText());
        await Call(owner,"GET","/api/payments/capabilities");
        Guid? shiftId = null;
        if (mode == "general_retail")
        {
            var config = factory.Services.GetRequiredService<IConfiguration>();
            var tenantId = Id(tenant);
            config["StockTransfers:EnabledTenantIds"] = tenantId.ToString();
            config["RegisterShifts:EnabledTenantIds"] = tenantId.ToString();
            // Only outbox persistence is enabled for the synthetic tenant; the
            // hosted worker was disabled before startup and no provider is contacted.
            config["Gowa:Enabled"] = "true";
            config[$"Gowa:Outlets:{main}:TenantId"] = tenantId.ToString();
            config[$"Gowa:Outlets:{main}:DeviceId"] = "synthetic-" + suffix;
            var consentPath = $"/api/customers/{customer}/notification-consent";
            var consent = await Call(owner, "GET", consentPath);
            var version = consent.GetProperty("contactVersion").GetString();
            Assert.False(Assert.Single(consent.GetProperty("purposes").EnumerateArray()
                .Where(x => x.GetProperty("purpose").GetString() == "receipt_v1")).GetProperty("granted").GetBoolean());
            await Call(owner, "POST", consentPath, new { purpose = "receipt_v1", granted = true, contactVersion = version });


            var transferRequest = new {
                requestId = Guid.NewGuid(), sourceOutletId = main, destinationOutletId = branch,
                reason = "Synthetic redistribution", lines = new[] { new { productId, quantity = 3 } }
            };
            var sends = await Task.WhenAll(
                Call(owner, "POST", "/api/stock-transfers", transferRequest),
                Call(owner, "POST", "/api/stock-transfers", transferRequest));
            Assert.Equal(Id(sends[0]), Id(sends[1]));
            Assert.Equal(7, (await Call(owner, "GET", $"/api/products/{productId}")).GetProperty("stok").GetInt32());
            var transferId = Id(sends[0]);
            var lineId = Id(Assert.Single(sends[0].GetProperty("lines").EnumerateArray()));
            owner.DefaultRequestHeaders.Remove("X-Outlet-Id");
            owner.DefaultRequestHeaders.Add("X-Outlet-Id", branch.ToString());
            Assert.Equal(0, (await Call(owner, "GET", $"/api/products/{productId}")).GetProperty("stok").GetInt32());
            var receipt = new { lines = new[] { new { lineId, quantity = 2 } }, discrepancyReason = "One missing in fixture" };
            var receipts = await Task.WhenAll(
                Call(owner, "POST", $"/api/stock-transfers/{transferId}/receive", receipt),
                Call(owner, "POST", $"/api/stock-transfers/{transferId}/receive", receipt));
            Assert.All(receipts, r => Assert.Equal("received_with_discrepancy", r.GetProperty("status").GetString()));
            Assert.Equal(2, (await Call(owner, "GET", $"/api/products/{productId}")).GetProperty("stok").GetInt32());
            owner.DefaultRequestHeaders.Remove("X-Outlet-Id");
            owner.DefaultRequestHeaders.Add("X-Outlet-Id", main.ToString());

            var open = new { requestId = Guid.NewGuid(), outletId = main, openingCash = 100000m };
            var shifts = await Task.WhenAll(
                Call(cashier, "POST", "/api/register-shifts", open),
                Call(cashier, "POST", "/api/register-shifts", open));
            shiftId = Id(shifts[0].GetProperty("shift"));
            Assert.Equal(shiftId.Value, Id(shifts[1].GetProperty("shift")));
        }
        Guid? variant=null;
        if(mode=="fashion_retail"){
            variant=Id(await Call(owner,"POST","/api/retail/variants",new {productId,sku="S0-NAVY-M-"+suffix,barcode="VAR-"+suffix,label="Navy / M",option1Name="Color",option1Value="Navy",option2Name="Size",option2Value="M",hargaModal=5000,hargaJual=10000,stok=10}));
            // Variant stock writes must serialize with transfer and cash sale.
            var adjustPath = $"/api/retail/variants/{variant}/stock";
            var adjustments = await Task.WhenAll(
                Call(owner, "POST", adjustPath, new { tipe = "masuk", jumlah = 2, keterangan = "Fixture adjustment A" }),
                Call(owner, "POST", adjustPath, new { tipe = "masuk", jumlah = 3, keterangan = "Fixture adjustment B" }));
            Assert.Equal(15, adjustments.Max(x => x.GetProperty("stok").GetInt32()));
            Assert.Equal(15, (await Call(owner, "GET", $"/api/products/{productId}")).GetProperty("stok").GetInt32());
            await Call(owner,"GET","/api/retail/catalog");
            await Call(owner,"GET","/api/retail/returns",expected:HttpStatusCode.BadRequest);
        }
        Guid? restaurantOrder=null,laundryOrder=null;
        if(mode=="food_beverage"){
            var table=Id(await Call(owner,"POST","/api/restaurant/tables",new {code="S0A",name="S0 table",capacity=4,active=true,sortOrder=1}));
            restaurantOrder=Id(await Call(cashier,"POST","/api/restaurant/orders",new {tableId=table}));
            await Call(cashier,"POST",$"/api/restaurant/orders/{restaurantOrder}/items",new {productId,qty=1,note="synthetic"});
            await Call(cashier,"POST",$"/api/restaurant/orders/{restaurantOrder}/send-to-kitchen");
            await Call(owner,"GET","/api/restaurant/kitchen");
        }
        if(mode=="laundry"){
            laundryOrder=Id(await Call(cashier,"POST","/api/laundry/work-orders",new {customerId=customer,promisedAt=DateTime.UtcNow.AddHours(6),notes="synthetic",items=new[]{new{productId,quantity=1m}}}));
            await Call(cashier,"POST",$"/api/laundry/work-orders/{laundryOrder}/status",new {status="in_progress",reason=""});
            await Call(cashier,"POST",$"/api/laundry/work-orders/{laundryOrder}/status",new {status="ready",reason=""});
        }
        if (mode == "salon_barbershop")
        {
            // Tomorrow in the tenant's local timezone avoids real-time boundary flakiness.
            var day = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow,
                TimeZoneInfo.FindSystemTimeZoneById("Asia/Jakarta"))).AddDays(1);
            var date = day.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
            var staff = Id(await Call(owner, "POST", "/api/karyawan", new {
                nama = "Synthetic stylist", jabatan = "Stylist", tanggalMasuk = date, status = "aktif"
            }));
            await Call(owner, "PUT", $"/api/attendance/employees/{staff}/schedule", new {
                days = new[] { new { dayOfWeek = (int)day.DayOfWeek, isWorkingDay = true, startTime = "09:00:00", endTime = "17:00:00" } }
            });
            var chair = Guid.NewGuid();
            const string configPath = "/api/salon/configuration";
            var before = await Call(owner, "GET", configPath);
            await Call(owner, "PUT", configPath, new {
                version = before.GetProperty("version").GetString(),
                configuration = new {
                    services = new[] { new { productId, durationMinutes = 30, bufferMinutes = 15, staffIds = new[] { staff }, commissionPercent = 10m } },
                    chairs = new[] { new { id = chair, code = "CI-1", active = true } }
                }
            });
            const string appointments = "/api/salon/appointments";
            var slotsPath = $"{appointments}/slots?date={date}&productId={productId}&staffId={staff}&chairId={chair}";
            var available = await Call(cashier, "GET", slotsPath);
            var time = available.GetProperty("slots")[0].GetProperty("startUtc").GetDateTimeOffset();
            var request = new {
                requestId = Guid.NewGuid(), productId, staffId = staff, chairId = chair,
                customerId = customer, start = time,
                configurationVersion = available.GetProperty("configurationVersion").GetString(),
                expectedPrice = available.GetProperty("price").GetDecimal()
            };
            var bookings = await Task.WhenAll(
                Call(cashier, "POST", appointments, request),
                Call(cashier, "POST", appointments, request));
            var appointmentId = Id(bookings[0]);
            Assert.Equal(appointmentId, Id(bookings[1]));
            Assert.Equal("booked", bookings[0].GetProperty("status").GetString());
            await Call(cashier, "POST", appointments, new {
                requestId = Guid.NewGuid(), request.productId, request.staffId, request.chairId,
                request.customerId, request.start, request.configurationVersion, request.expectedPrice
            }, HttpStatusCode.Conflict);
            var after = await Call(cashier, "GET", slotsPath);
            Assert.DoesNotContain(after.GetProperty("slots").EnumerateArray(),
                x => x.GetProperty("startUtc").GetDateTimeOffset() == time);
            await Call(cashier, "POST", $"{appointments}/{appointmentId}/start", expected: HttpStatusCode.Conflict);
            var checkout = await Call(cashier, "GET", $"{appointments}/{appointmentId}/checkout");
            Assert.False(checkout.GetProperty("enabled").GetBoolean());
            await Call(cashier, "POST", $"{appointments}/{appointmentId}/cancel", new { reason = "Synthetic cancellation" });
            var reopened = await Call(cashier, "GET", slotsPath);
            Assert.Contains(reopened.GetProperty("slots").EnumerateArray(),
                x => x.GetProperty("startUtc").GetDateTimeOffset() == time);
            output.WriteLine("Salon configuration, real PG booking replay, slot conflict, early-start rejection, disabled checkout and cancel/reopen passed.");
        }
        var quote=(await Call(cashier,"POST","/api/v2/sales/quotes",new {outletId=main,customerId=customer,lines=new[]{new{productId,variantId=variant,quantity=1m}}})).GetProperty("data");
        var total=quote.GetProperty("total").GetDecimal();
        Assert.Equal(10000m,total);
        cashier.DefaultRequestHeaders.Add("Idempotency-Key",Guid.NewGuid().ToString("N"));
        var cashInput=new {quoteId=quote.GetProperty("quoteId").GetGuid(),quoteVersion=quote.GetProperty("quoteVersion").GetGuid(),amountReceived=total};
        var sale=(await Call(cashier,"POST","/api/v2/sales/cash",cashInput)).GetProperty("data");
        var saleId=Id(sale);
        var replay=(await Call(cashier,"POST","/api/v2/sales/cash",cashInput)).GetProperty("data");
        Assert.Equal(saleId,Id(replay));
        Assert.Equal(total,sale.GetProperty("total").GetDecimal());
        await Call(cashier,"GET",$"/api/transactions/{saleId}");
        if (mode == "fashion_retail")
            Assert.Empty((await Call(owner,"GET",$"/api/retail/returns?transactionId={saleId}")).EnumerateArray());
        await Call(owner,"GET","/api/laporan/summary");
        if (shiftId is Guid activeShift)
        {
            var path = $"/api/register-shifts/{activeShift}";
            var report = await Call(cashier, "GET", path);
            Assert.Equal(10000m, report.GetProperty("cashSales").GetDecimal());
            var outbox = await Call(owner, "GET", "/api/whatsapp/outbox");
            var notification = Assert.Single(outbox.EnumerateArray());
            Assert.Equal(saleId, notification.GetProperty("eventId").GetGuid());
            Assert.Equal("queued", notification.GetProperty("state").GetString());
            Assert.Equal("receipt_v1", notification.GetProperty("template").GetString());
            var consentPath = $"/api/customers/{customer}/notification-consent";
            await Call(owner, "POST", consentPath, new { purpose = "receipt_v1", granted = false });
            var revoked = await Call(owner, "GET", consentPath);
            Assert.False(Assert.Single(revoked.GetProperty("purposes").EnumerateArray()
                .Where(x => x.GetProperty("purpose").GetString() == "receipt_v1")).GetProperty("granted").GetBoolean());
            await Call(owner, "POST", $"/api/whatsapp/outbox/{Id(notification)}/cancel");
            var cancelled = Assert.Single((await Call(owner, "GET", "/api/whatsapp/outbox")).EnumerateArray());
            Assert.Equal("CANCELLED_BY_ADMIN", cancelled.GetProperty("errorCode").GetString());

            Assert.Equal(110000m, report.GetProperty("expectedCash").GetDecimal());
            var payout = new { requestId = Guid.NewGuid(), kind = "cash_out", amount = 5000m, reason = "Synthetic payout" };
            var payouts = await Task.WhenAll(
                Call(cashier, "POST", path + "/movements", payout),
                Call(cashier, "POST", path + "/movements", payout));
            Assert.All(payouts, r => Assert.Equal(105000m, r.GetProperty("expectedCash").GetDecimal()));
            var closed = await Call(cashier, "POST", path + "/close",
                new { actualCash = 100000m, expectedCash = 105000m, reason = "Synthetic variance" });
            Assert.Equal(-5000m, closed.GetProperty("shift").GetProperty("difference").GetDecimal());
            Assert.Equal(6, (await Call(owner, "GET", $"/api/products/{productId}")).GetProperty("stok").GetInt32());
            output.WriteLine("S4 duplicate transfer, receipt, shift and movement replay assertions passed.");
        }

        output.WriteLine($"MODE {mode} cash {total}, sale {saleId}, tenant {Id(tenant)}, outlet {main}, second outlet {branch}, replay matched");
        if(restaurantOrder.HasValue) await Call(cashier,"POST",$"/api/restaurant/orders/{restaurantOrder}/close",new {transactionId=saleId});
        if(laundryOrder.HasValue) {
            await Call(cashier,"POST",$"/api/laundry/work-orders/{laundryOrder}/complete-payment",new {transactionId=saleId});
            await Call(cashier,"POST",$"/api/laundry/work-orders/{laundryOrder}/status",new {status="completed",reason=""});
        }
    }
}
