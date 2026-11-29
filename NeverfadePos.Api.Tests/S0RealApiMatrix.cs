using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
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
            Skip = "Requires explicitly selected retired cash-gate fixture database.";
    }
}
public sealed class S0RealApiMatrix(ITestOutputHelper output)
{
    private static string SafeConnection()
    {
        var c = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("NF_S0_TEST_DB"));
        // Reuse only the retired, dedicated cash-gate database and its existing application role.
        // Do not target the public environment, create a new DB/schema, or use an admin role.
        if (c.Host is not ("/var/run/postgresql" or "127.0.0.1") ||
            c.Database != "neverfade_s2_cash_gate" || c.Username != "neverfade_s1_qa" ||
            (!string.IsNullOrEmpty(c.SearchPath) && c.SearchPath != "public") || c.Pooling)
            throw new InvalidOperationException("Refusing connection outside the existing cash-gate fixture.");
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
                ["Mfa:EncryptionKey"] = Convert.ToBase64String(new byte[32]),
                ["Payments:Mode"] = "Disabled", ["Bootstrap:Enabled"] = "false",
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
            hargaModal=service?0:5000,hargaJual=10000,stok=service?0:10,supplier="",satuan=service?"kg":"pcs",
            deskripsi="synthetic",type=service?ProductTypes.Service:ProductTypes.Goods,tracksStock=!service,quantityPrecision=service?2:0
        });
        var productId=Id(product);
        var customer=Id(await Call(owner,"POST","/api/customers",new {nama="S0 customer",hp="",email="",alamat=""}));
        var list=await Call(cashier,"GET","/api/products");
        Assert.Contains(productId.ToString(),list.GetRawText());
        await Call(owner,"GET","/api/payments/capabilities");
        Guid? variant=null;
        if(mode=="fashion_retail"){
            variant=Id(await Call(owner,"POST","/api/retail/variants",new {productId,sku="S0-NAVY-M-"+suffix,barcode="VAR-"+suffix,label="Navy / M",option1Name="Color",option1Value="Navy",option2Name="Size",option2Value="M",hargaModal=5000,hargaJual=10000,stok=10}));
            await Call(owner,"GET","/api/retail/catalog");
            await Call(owner,"GET","/api/retail/returns");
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
        var quote=(await Call(cashier,"POST","/api/v2/sales/quotes",new {outletId=main,lines=new[]{new{productId,variantId=variant,quantity=1m}}})).GetProperty("data");
        var total=quote.GetProperty("total").GetDecimal();
        Assert.Equal(10000m,total);
        cashier.DefaultRequestHeaders.Add("Idempotency-Key",Guid.NewGuid().ToString("N"));
        var cashInput=new {quoteId=quote.GetProperty("quoteId").GetGuid(),quoteVersion=quote.GetProperty("quoteVersion").GetInt32(),amountReceived=total};
        var sale=(await Call(cashier,"POST","/api/v2/sales/cash",cashInput)).GetProperty("data");
        var saleId=Id(sale);
        var replay=(await Call(cashier,"POST","/api/v2/sales/cash",cashInput)).GetProperty("data");
        Assert.Equal(saleId,Id(replay));
        Assert.Equal(total,sale.GetProperty("total").GetDecimal());
        await Call(cashier,"GET",$"/api/transactions/{saleId}");
        await Call(owner,"GET","/api/laporan/summary");
        output.WriteLine($"MODE {mode} cash {total}, sale {saleId}, tenant {Id(tenant)}, outlet {main}, second outlet {branch}, replay matched");
        if(restaurantOrder.HasValue) await Call(cashier,"POST",$"/api/restaurant/orders/{restaurantOrder}/close",new {transactionId=saleId});
        if(laundryOrder.HasValue) {
            await Call(cashier,"POST",$"/api/laundry/work-orders/{laundryOrder}/complete-payment",new {transactionId=saleId});
            await Call(cashier,"POST",$"/api/laundry/work-orders/{laundryOrder}/status",new {status="completed",reason=""});
        }
    }
}
