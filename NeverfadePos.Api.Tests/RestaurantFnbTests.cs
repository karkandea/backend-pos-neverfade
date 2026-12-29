using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NeverfadePos.Api.Auth;
using NeverfadePos.Api.BusinessModes;
using NeverfadePos.Api.Data;
using NeverfadePos.Api.DTOs.Auth;
using NeverfadePos.Api.DTOs.Restaurant;
using NeverfadePos.Api.DTOs.Transaction;
using NeverfadePos.Api.Entities;
using Xunit;

namespace NeverfadePos.Api.Tests;

public sealed class RestaurantFnbTests
{
    [Fact]
    public async Task GeneralRetail_CannotAccessRestaurantCapabilityEndpoints()
    {
        await using var factory = new RestaurantApiFactory();
        using var owner = await CreateTenantClientAsync(factory, "owner", "owner123");

        var response = await owner.GetAsync("/api/restaurant/tables");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task S6_CashChecks_CloseOnlyWhenAllPaid()
    {
        await using var factory = new RestaurantApiFactory();
        await EnableFoodBeverageAsync(factory);
        var product = await SeedProductAsync(factory);
        using var owner = await CreateTenantClientAsync(factory, "owner", "owner123");
        using var cashier = await CreateTenantClientAsync(factory, "kasir", "kasir123");
        var table = await CreateTableAsync(owner, "S6-CASH", "Split cash");
        var order = await OpenOrderAsync(cashier, table.Id);
        var root = $"/api/restaurant/orders/{order.Id}";
        Assert.Equal(HttpStatusCode.OK,(await cashier.PostAsJsonAsync(root+"/items",new {productId=product.Id,qty=3})).StatusCode);
        var sent=await cashier.PostAsync(root+"/send-to-kitchen",null);
        Assert.Equal(HttpStatusCode.OK,sent.StatusCode);
        var queued=(await sent.Content.ReadFromJsonAsync<RestaurantOrderDto>())!;
        var item=Assert.Single(queued.Items);
        var allocated=await cashier.PostAsJsonAsync(root+"/split",new RestaurantSplitRequest(Guid.NewGuid(),queued.Version,new(){new(){new(item.Id,1)},new(){new(item.Id,2)}}));
        Assert.Equal(HttpStatusCode.OK,allocated.StatusCode);
        var current=(await allocated.Content.ReadFromJsonAsync<RestaurantOrderDto>())!;
        var plan=current.SplitPlan!;
        foreach(var check in plan.Checks)
        {
            var preparePath=root+"/split/"+check.Id+"/prepare";
            var attempt=new PrepareRestaurantCheck(plan.Id,Guid.NewGuid(),current.Version,check.Total??check.Subtotal);
            var prepared=await cashier.PostAsJsonAsync(preparePath,attempt);
            Assert.Equal(HttpStatusCode.OK,prepared.StatusCode);
            current=(await prepared.Content.ReadFromJsonAsync<RestaurantOrderDto>())!;
            Assert.Equal(attempt.AttemptId,current.SplitPlan!.Checks.Single(c=>c.Id==check.Id).CashAttempt!.Id);
            Assert.Equal(HttpStatusCode.OK,(await cashier.PostAsJsonAsync(preparePath,attempt)).StatusCode);
            Assert.Equal(HttpStatusCode.Conflict,(await owner.PostAsJsonAsync(preparePath,attempt)).StatusCode);
            Assert.Equal(HttpStatusCode.Conflict,(await owner.PostAsJsonAsync(root+"/split/reset",new RestaurantSplitReset(plan.Id,current.Version))).StatusCode);
            if(check.Number==1)
            {
                var abandonPath=root+"/split/"+check.Id+"/abandon";
                var abandon=new AbandonRestaurantCheck(plan.Id,attempt.AttemptId,"Fixture: no cash received");
                Assert.Equal(HttpStatusCode.Forbidden,(await cashier.PostAsJsonAsync(abandonPath,abandon)).StatusCode);
                var released=await owner.PostAsJsonAsync(abandonPath,abandon);
                Assert.Equal(HttpStatusCode.OK,released.StatusCode);
                current=(await released.Content.ReadFromJsonAsync<RestaurantOrderDto>())!;
                Assert.Null(current.SplitPlan!.Checks.Single(c=>c.Id==check.Id).CashAttempt);
                attempt=attempt with { AttemptId=Guid.NewGuid(),ExpectedVersion=current.Version };
                prepared=await cashier.PostAsJsonAsync(preparePath,attempt);
                Assert.Equal(HttpStatusCode.OK,prepared.StatusCode);
                current=(await prepared.Content.ReadFromJsonAsync<RestaurantOrderDto>())!;
            }
            var payload=new CreateTransactionDto { RestaurantCashAttemptId=attempt.AttemptId,
                RestaurantOrderId=order.Id,RestaurantOrderVersion=current.Version,RestaurantSplitPlanId=plan.Id,RestaurantCheckId=check.Id,
                Items=check.Lines.Select(l=>new CreateTransactionItemDto{Id=l.ProductId,RestaurantOrderItemId=l.ItemId,Nama=l.Name,Qty=l.Quantity,Quantity=l.Quantity,HargaJual=l.UnitPrice,Subtotal=l.Subtotal}).ToList(),
                Subtotal=check.Subtotal,Total=check.Subtotal,Dibayar=check.Subtotal,MetodePembayaran="tunai"
            };
            payload.RestaurantCashAttemptId=Guid.NewGuid();
            Assert.Equal(HttpStatusCode.Conflict,(await cashier.PostAsJsonAsync("/api/transactions",payload)).StatusCode);
            payload.RestaurantCashAttemptId=attempt.AttemptId;
            var paid=await cashier.PostAsJsonAsync("/api/transactions",payload);
            Assert.Equal(HttpStatusCode.OK,paid.StatusCode);
            var receipt=(await paid.Content.ReadFromJsonAsync<TransactionDto>())!;
            var replay=await cashier.PostAsJsonAsync("/api/transactions",payload);
            Assert.Equal(HttpStatusCode.OK,replay.StatusCode);
            Assert.Equal(receipt.Id,(await replay.Content.ReadFromJsonAsync<TransactionDto>())!.Id);
            current=(await cashier.GetFromJsonAsync<RestaurantOrderDto>(root))!;
            Assert.Equal(receipt.Id,current.SplitPlan!.Checks.Single(x=>x.Id==check.Id).TransactionId);
            Assert.Equal(check.Number==1?RestaurantConstants.OrderOpen:RestaurantConstants.OrderClosed,current.Status);
        }
        var paidCheck=current.SplitPlan!.Checks[0];
        var refundPath=$"/api/restaurant/refunds/{paidCheck.TransactionId}";
        Assert.Equal(HttpStatusCode.Forbidden,(await cashier.GetAsync(refundPath)).StatusCode);
        var amount=paidCheck.Total??paidCheck.Subtotal;
        var requestId=Guid.NewGuid();
        var prepare=new {requestId,amount,reason="Fixture refund",cashReturned=false};
        var confirm=new {requestId,amount,reason="Fixture refund",cashReturned=true};
        Assert.Equal(HttpStatusCode.Conflict,(await owner.PostAsJsonAsync(refundPath+"/prepare",prepare)).StatusCode);
        await using var scope=factory.Services.CreateAsyncScope();
        var db=scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var tenantId=await db.Tenants.Where(x=>x.Slug=="warung-lumpia-beef").Select(x=>x.Id).SingleAsync();
        factory.Services.GetRequiredService<IConfiguration>()["RegisterShifts:EnabledTenantIds"]=tenantId.ToString();
        using var tenantScope=scope.ServiceProvider.GetRequiredService<ITrustedTenantExecutionScope>().Begin(tenantId,"fixture-refund");
        var outletId=await db.Outlets.Where(x=>x.IsDefault).Select(x=>x.Id).SingleAsync();
        var opened=await owner.PostAsJsonAsync("/api/register-shifts",new {requestId=Guid.NewGuid(),outletId,openingCash=100000m});
        Assert.Equal(HttpStatusCode.OK,opened.StatusCode);
        var shift=(await opened.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>()).GetProperty("shift").GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.Conflict,(await owner.PostAsJsonAsync(refundPath,confirm)).StatusCode);
        Assert.Equal(HttpStatusCode.OK,(await owner.PostAsJsonAsync(refundPath+"/prepare",prepare)).StatusCode);
        Assert.Equal(HttpStatusCode.OK,(await owner.PostAsJsonAsync(refundPath+"/prepare",prepare)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict,(await owner.PostAsJsonAsync($"/api/register-shifts/{shift}/close",new {actualCash=100000m})).StatusCode);
        var refunded=await owner.PostAsJsonAsync(refundPath,confirm);
        Assert.Equal(HttpStatusCode.OK,refunded.StatusCode);
        var refund=(await refunded.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>()).GetProperty("id").GetGuid();
        var replayRefund=await owner.PostAsJsonAsync(refundPath,confirm);
        Assert.Equal(HttpStatusCode.OK,replayRefund.StatusCode);
        Assert.Equal(refund,(await replayRefund.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>()).GetProperty("id").GetGuid());
        var ledger=await db.CashMovements.AsNoTracking().SingleAsync(x=>x.RetailReturnId==refund);
        Assert.Equal(amount,ledger.Amount);
        var lines=await db.RetailReturnItems.AsNoTracking().Where(x=>x.RetailReturnId==refund).ToListAsync();
        Assert.Equal(amount,lines.Sum(x=>x.RefundAmount));
        Assert.All(lines,x=>Assert.False(x.Restock));
        var after=(await cashier.GetFromJsonAsync<RestaurantOrderDto>(root))!;
        Assert.Equal(RestaurantConstants.OrderClosed,after.Status);
    }

    [Fact]
    public async Task S6_MoveTable_PreservesSentItems_RejectsOccupiedTarget_AndReplays()
    {
        await using var factory = new RestaurantApiFactory();
        await EnableFoodBeverageAsync(factory);
        var product = await SeedProductAsync(factory);
        using var owner = await CreateTenantClientAsync(factory, "owner", "owner123");
        using var cashier = await CreateTenantClientAsync(factory, "kasir", "kasir123");
        var source = await CreateTableAsync(owner, "S6-A", "Source");
        var target = await CreateTableAsync(owner, "S6-B", "Target");
        var occupied = await CreateTableAsync(owner, "S6-C", "Occupied");
        await OpenOrderAsync(cashier, occupied.Id);
        var order = await OpenOrderAsync(cashier, source.Id);
        var root = $"/api/restaurant/orders/{order.Id}";
        Assert.Equal(HttpStatusCode.OK,(await cashier.PostAsJsonAsync(root+"/items",
            new {productId=product.Id,qty=2})).StatusCode);
        var sent = await cashier.PostAsync(root+"/send-to-kitchen",null);
        Assert.Equal(HttpStatusCode.OK,sent.StatusCode);
        var before = (await sent.Content.ReadFromJsonAsync<RestaurantOrderDto>())!;
        var move = new MoveRestaurantTableRequestDto {
            SourceTableId=source.Id, TargetTableId=occupied.Id,
            ExpectedVersion=before.Version,RequestId=Guid.NewGuid()
        };
        Assert.Equal(HttpStatusCode.Conflict,(await cashier.PostAsJsonAsync(root+"/move-table",move)).StatusCode);
        move.TargetTableId=target.Id;
        move.ExpectedVersion=before.Version-1;
        Assert.Equal(HttpStatusCode.Conflict,(await cashier.PostAsJsonAsync(root+"/move-table",move)).StatusCode);
        move.ExpectedVersion=before.Version;
        var moved=await cashier.PostAsJsonAsync(root+"/move-table",move);
        Assert.Equal(HttpStatusCode.OK,moved.StatusCode);
        var after=(await moved.Content.ReadFromJsonAsync<RestaurantOrderDto>())!;
        Assert.Equal(order.Id,after.Id);
        Assert.Equal(target.Id,after.TableId);
        Assert.Equal(before.Subtotal,after.Subtotal);
        Assert.Equal(before.Items[0].Id,after.Items[0].Id);
        Assert.Equal(before.Items[0].DispatchRevision,after.Items[0].DispatchRevision);
        Assert.Equal(before.Items[0].QueuedAt,after.Items[0].QueuedAt);
        var replay=await cashier.PostAsJsonAsync(root+"/move-table",move);
        Assert.Equal(HttpStatusCode.OK,replay.StatusCode);
        Assert.Equal(after.Version,(await replay.Content.ReadFromJsonAsync<RestaurantOrderDto>())!.Version);
        var tables=(await cashier.GetFromJsonAsync<List<RestaurantTableDto>>("/api/restaurant/tables"))!;
        Assert.Null(tables.Single(x=>x.Id==source.Id).OpenOrderId);
        Assert.Equal(order.Id,tables.Single(x=>x.Id==target.Id).OpenOrderId);
        var ticket=Assert.Single((await cashier.GetFromJsonAsync<List<KitchenQueueOrderDto>>("/api/restaurant/kitchen"))!);
        Assert.Equal(target.Id,ticket.TableId);
        Assert.Equal(before.Items[0].Id,Assert.Single(ticket.Items).Id);
    }

    [Fact]
    public async Task S5_KitchenStations_RouteImmutableLines_AndNumberIncrementalDispatch()
    {
        await using var factory = new RestaurantApiFactory();
        await EnableFoodBeverageAsync(factory);
        var food = await SeedProductAsync(factory, "S5-FOOD", "Food fixture", 20000m);
        var drink = await SeedProductAsync(factory, "S5-DRINK", "Drink fixture", 10000m);
        using var owner = await CreateTenantClientAsync(factory, "owner", "owner123");
        using var cashier = await CreateTenantClientAsync(factory, "kasir", "kasir123");
        var stationPath = $"/api/restaurant/stations/{drink.Id}";
        var route = new { expectedStation = "kitchen", station = "bar" };
        Assert.Equal(HttpStatusCode.Forbidden, (await cashier.PutAsJsonAsync(stationPath, route)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await owner.PutAsJsonAsync(stationPath, route)).StatusCode);
        var opened = await cashier.PostAsJsonAsync("/api/restaurant/orders",
            new { orderType = "takeaway", requestId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.OK, opened.StatusCode);
        var order = (await opened.Content.ReadFromJsonAsync<RestaurantOrderDto>())!;
        var root = $"/api/restaurant/orders/{order.Id}";
        Assert.Equal(HttpStatusCode.OK, (await cashier.PostAsJsonAsync(root + "/items",
            new { productId = food.Id, qty = 1 })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await cashier.PostAsJsonAsync(root + "/items",
            new { productId = drink.Id, qty = 1 })).StatusCode);
        var firstSend = await cashier.PostAsync(root + "/send-to-kitchen", null);
        Assert.Equal(HttpStatusCode.OK, firstSend.StatusCode);
        var first = (await firstSend.Content.ReadFromJsonAsync<RestaurantOrderDto>())!;
        Assert.All(first.Items, item => Assert.Equal(1, item.DispatchRevision));
        var barItem = Assert.Single(first.Items.Where(x => x.KitchenStation == "bar"));
        var retry = await cashier.PostAsync(root + "/send-to-kitchen", null);
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        Assert.All((await retry.Content.ReadFromJsonAsync<RestaurantOrderDto>())!.Items,
            item => Assert.Equal(1, item.DispatchRevision));
        Assert.Equal(HttpStatusCode.OK, (await owner.PutAsJsonAsync(stationPath,
            new { expectedStation = "bar", station = "kitchen" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await cashier.PostAsJsonAsync(root + "/items",
            new { productId = drink.Id, qty = 1 })).StatusCode);
        var secondSend = await cashier.PostAsync(root + "/send-to-kitchen", null);
        Assert.Equal(HttpStatusCode.OK, secondSend.StatusCode);
        var second = (await secondSend.Content.ReadFromJsonAsync<RestaurantOrderDto>())!;
        var secondBatch = Assert.Single(second.Items.Where(x => x.DispatchRevision == 2));
        Assert.Equal("kitchen", secondBatch.KitchenStation);
        Assert.Equal("bar", second.Items.Single(x => x.Id == barItem.Id).KitchenStation);
        var barQueue = Assert.Single((await cashier.GetFromJsonAsync<List<KitchenQueueOrderDto>>(
            "/api/restaurant/kitchen?station=bar"))!);
        Assert.Equal(barItem.Id, Assert.Single(barQueue.Items).Id);
        var kitchenQueue = Assert.Single((await cashier.GetFromJsonAsync<List<KitchenQueueOrderDto>>(
            "/api/restaurant/kitchen?station=kitchen"))!);
        Assert.Equal(2, kitchenQueue.Items.Count);
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await cashier.GetAsync("/api/restaurant/kitchen?station=unknown")).StatusCode);
    }

    [Fact]
    public async Task S5_ModifierSnapshot_AndOrderBoundCashReplay()
    {
        await using var factory = new RestaurantApiFactory();
        await EnableFoodBeverageAsync(factory);
        var product = await SeedProductAsync(factory);
        using var owner = await CreateTenantClientAsync(factory, "owner", "owner123");
        using var cashier = await CreateTenantClientAsync(factory, "kasir", "kasir123");
        var modifierPath = $"/api/restaurant/modifiers/{product.Id}";
        var initial = (await owner.GetFromJsonAsync<RestaurantModifierCatalog>(modifierPath))!;
        var option = new RestaurantModifierOption(Guid.NewGuid(), "Extra shot", 5000m);
        var groups = new List<RestaurantModifierGroup> { new(Guid.NewGuid(), "Topping", 1, 1, new() {option}) };
        var update = new RestaurantModifierUpdate(initial.Version, groups);
        Assert.Equal(HttpStatusCode.Forbidden, (await cashier.PutAsJsonAsync(modifierPath, update)).StatusCode);
        var saved = await owner.PutAsJsonAsync(modifierPath, update);
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var catalog = (await saved.Content.ReadFromJsonAsync<RestaurantModifierCatalog>())!;
        var opened = await cashier.PostAsJsonAsync("/api/restaurant/orders", new {orderType="takeaway",requestId=Guid.NewGuid()});
        Assert.Equal(HttpStatusCode.OK, opened.StatusCode);
        var order = (await opened.Content.ReadFromJsonAsync<RestaurantOrderDto>())!;
        var root = $"/api/restaurant/orders/{order.Id}";
        var invalid = await cashier.PostAsJsonAsync(root+"/items",new {productId=product.Id,qty=1,modifierCatalogVersion=catalog.Version});
        Assert.Equal(HttpStatusCode.UnprocessableEntity,invalid.StatusCode);
        var stale = await cashier.PostAsJsonAsync(root+"/items",new {productId=product.Id,qty=1,modifierOptionIds=new[]{option.Id},modifierCatalogVersion=initial.Version});
        Assert.Equal(HttpStatusCode.Conflict,stale.StatusCode);
        var added = await cashier.PostAsJsonAsync(root+"/items",new {productId=product.Id,qty=2,modifierOptionIds=new[]{option.Id},modifierCatalogVersion=catalog.Version});
        Assert.Equal(HttpStatusCode.OK,added.StatusCode);
        var item = Assert.Single((await added.Content.ReadFromJsonAsync<RestaurantOrderDto>())!.Items);
        Assert.Equal(product.HargaJual+5000m,item.HargaJual);
        Assert.Equal(option.Id,Assert.Single(item.Modifiers).OptionId);
        var changedGroups = new List<RestaurantModifierGroup> {groups[0] with {Options=new(){option with {Price=9000m}}}};
        Assert.Equal(HttpStatusCode.OK,(await owner.PutAsJsonAsync(modifierPath,new RestaurantModifierUpdate(catalog.Version,changedGroups))).StatusCode);
        var sent = await cashier.PostAsync(root+"/send-to-kitchen",null);
        Assert.Equal(HttpStatusCode.OK,sent.StatusCode);
        var queued = (await sent.Content.ReadFromJsonAsync<RestaurantOrderDto>())!;
        Assert.Equal(item.HargaJual*2,queued.Subtotal);
        var sale = new CreateTransactionDto {
            RestaurantOrderId=queued.Id, RestaurantOrderVersion=queued.Version,
            Items=new(){new CreateTransactionItemDto {Id=product.Id,RestaurantOrderItemId=item.Id,
                Nama=item.Nama,HargaJual=item.HargaJual,Qty=2,Quantity=2,Subtotal=queued.Subtotal}},
            Subtotal=queued.Subtotal,Total=queued.Subtotal,MetodePembayaran="tunai",Dibayar=queued.Subtotal
        };
        var paid = await cashier.PostAsJsonAsync("/api/transactions",sale);
        Assert.Equal(HttpStatusCode.OK,paid.StatusCode);
        var trx = (await paid.Content.ReadFromJsonAsync<TransactionDto>())!;
        Assert.Equal(queued.Subtotal,trx.Total);
        var closed = (await cashier.GetFromJsonAsync<RestaurantOrderDto>(root))!;
        Assert.Equal(trx.Id,closed.TransactionId);
        Assert.Equal(RestaurantConstants.OrderClosed,closed.Status);
        var replay = await cashier.PostAsJsonAsync("/api/transactions",sale);
        Assert.Equal(HttpStatusCode.OK,replay.StatusCode);
        Assert.Equal(trx.Id,(await replay.Content.ReadFromJsonAsync<TransactionDto>())!.Id);
        Assert.Contains((await cashier.GetFromJsonAsync<List<KitchenQueueOrderDto>>("/api/restaurant/kitchen"))!,x=>x.OrderId==order.Id);
    }

    [Fact]
    public async Task S5_Takeaway_WithoutTable_IsRecoverable_AndEntersKitchen()
    {
        await using var factory = new RestaurantApiFactory();
        await EnableFoodBeverageAsync(factory);
        var product = await SeedProductAsync(factory);
        using var owner = await CreateTenantClientAsync(factory, "owner", "owner123");
        using var cashier = await CreateTenantClientAsync(factory, "kasir", "kasir123");
        var path = "/api/restaurant/orders";
        var request = new { orderType = "takeaway", requestId = Guid.NewGuid() };
        var opened = await cashier.PostAsJsonAsync(path, request);
        Assert.Equal(HttpStatusCode.OK, opened.StatusCode);
        var order = (await opened.Content.ReadFromJsonAsync<RestaurantOrderDto>())!;
        Assert.Null(order.TableId);
        Assert.Equal("takeaway", order.OrderType);
        Assert.Equal("Takeaway", order.TableName);
        var replay = await cashier.PostAsJsonAsync(path, request);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        Assert.Equal(order.Id, (await replay.Content.ReadFromJsonAsync<RestaurantOrderDto>())!.Id);
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync(path, request)).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await cashier.PostAsJsonAsync(path,
            new { orderType = "takeaway" })).StatusCode);
        var second = await cashier.PostAsJsonAsync(path, new { orderType = "takeaway", requestId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.NotEqual(order.Id, (await second.Content.ReadFromJsonAsync<RestaurantOrderDto>())!.Id);
        Assert.Empty((await cashier.GetFromJsonAsync<List<RestaurantTableDto>>("/api/restaurant/tables"))!);
        Assert.Equal(2, (await cashier.GetFromJsonAsync<List<RestaurantOrderDto>>(path + "/open"))!.Count);
        Assert.Equal(HttpStatusCode.OK, (await cashier.PostAsJsonAsync(path + "/" + order.Id + "/items",
            new { productId = product.Id, qty = 2 })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await cashier.PostAsync(path + "/" + order.Id + "/send-to-kitchen", null)).StatusCode);
        var ticket = Assert.Single((await cashier.GetFromJsonAsync<List<KitchenQueueOrderDto>>("/api/restaurant/kitchen"))!);
        Assert.Equal(order.Id, ticket.OrderId);
        Assert.Equal("takeaway", ticket.OrderType);
        Assert.Null(ticket.TableId);
        Assert.Equal(2, Assert.Single(ticket.Items).Qty);
        var paidId = await SeedPaidTransactionAsync(factory, product, qty: 2);
        Assert.Equal(HttpStatusCode.OK, (await cashier.PostAsJsonAsync(path + "/" + order.Id + "/close",
            new { transactionId = paidId })).StatusCode);
        var closedReplay = await cashier.PostAsJsonAsync(path, request);
        Assert.Equal(HttpStatusCode.OK, closedReplay.StatusCode);
        Assert.Equal(RestaurantConstants.OrderClosed,
            (await closedReplay.Content.ReadFromJsonAsync<RestaurantOrderDto>())!.Status);
    }

    [Fact]
    public async Task S5_OrderSession_GuestCapacity_AndStaleDraftGuard()
    {
        await using var factory = new RestaurantApiFactory();
        await EnableFoodBeverageAsync(factory);
        var product = await SeedProductAsync(factory);
        using var owner = await CreateTenantClientAsync(factory, "owner", "owner123");
        using var waiter = await CreateTenantClientAsync(factory, "kasir", "kasir123");
        var table = await CreateTableAsync(owner, "S5", "Meja S5");
        var path = "/api/restaurant/orders";
        Assert.Equal(HttpStatusCode.Conflict, (await waiter.PostAsJsonAsync(path,
            new { tableId = table.Id, guestCount = table.Capacity + 1 })).StatusCode);
        var response = await waiter.PostAsJsonAsync(path, new { tableId = table.Id, guestCount = 2 });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var opened = (await response.Content.ReadFromJsonAsync<RestaurantOrderDto>())!;
        Assert.Equal(2, opened.GuestCount);
        var same = (await (await owner.PostAsJsonAsync(path,
            new { tableId = table.Id, guestCount = 1 })).Content.ReadFromJsonAsync<RestaurantOrderDto>())!;
        Assert.Equal(opened.Id, same.Id);
        Assert.Equal(2, same.GuestCount);
        var items = path + "/" + opened.Id + "/items";
        waiter.DefaultRequestHeaders.Add("X-Order-Version", opened.Version.ToString());
        var first = await waiter.PostAsJsonAsync(items, new { productId = product.Id, qty = 1 });
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var changed = (await first.Content.ReadFromJsonAsync<RestaurantOrderDto>())!;
        Assert.True(changed.Version > opened.Version);
        var stale = await waiter.PostAsJsonAsync(items, new { productId = product.Id, qty = 1 });
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Contains("RESTAURANT_ORDER_STALE", await stale.Content.ReadAsStringAsync());
        waiter.DefaultRequestHeaders.Remove("X-Order-Version");
        waiter.DefaultRequestHeaders.Add("X-Order-Version", changed.Version.ToString());
        var sendPath = path + "/" + opened.Id + "/send-to-kitchen";
        var sent = await waiter.PostAsync(sendPath, null);
        Assert.Equal(HttpStatusCode.OK, sent.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await waiter.PostAsync(sendPath, null)).StatusCode);
        var order = (await sent.Content.ReadFromJsonAsync<RestaurantOrderDto>())!;
        owner.DefaultRequestHeaders.Add("X-Order-Version", order.Version.ToString());
        Assert.Equal(HttpStatusCode.OK, (await owner.PostAsJsonAsync(items, new { productId = product.Id, qty = 1 })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await waiter.PostAsync(sendPath, null)).StatusCode);
        var current = await owner.GetFromJsonAsync<RestaurantOrderDto>(path + "/" + opened.Id);
        Assert.Single(current!.Items.Where(x => x.KitchenStatus == RestaurantConstants.KitchenDraft));
        Assert.Single(current.Items.Where(x => x.KitchenStatus == RestaurantConstants.KitchenQueued));
    }

    [Fact]
    public async Task FoodBeverage_TableOrderKitchenFlow_IsStrict()
    {
        await using var factory = new RestaurantApiFactory();
        await EnableFoodBeverageAsync(factory);
        var product = await SeedProductAsync(factory);

        using var owner = await CreateTenantClientAsync(factory, "owner", "owner123");
        using var kasir = await CreateTenantClientAsync(factory, "kasir", "kasir123");

        var table = await CreateTableAsync(owner, "A1", "Meja A1");
        var opened = await OpenOrderAsync(kasir, table.Id);

        var duplicateOpen = await kasir.PostAsJsonAsync(
            "/api/restaurant/orders",
            new { tableId = table.Id });
        var duplicateBody = await duplicateOpen.Content.ReadFromJsonAsync<RestaurantOrderDto>();

        Assert.Equal(HttpStatusCode.OK, duplicateOpen.StatusCode);
        Assert.Equal(opened.Id, duplicateBody!.Id);

        var addResponse = await kasir.PostAsJsonAsync(
            $"/api/restaurant/orders/{opened.Id}/items",
            new { productId = product.Id, qty = 2, note = "Tanpa es" });

        Assert.Equal(HttpStatusCode.OK, addResponse.StatusCode);
        var withItem = await addResponse.Content.ReadFromJsonAsync<RestaurantOrderDto>();
        Assert.NotNull(withItem);
        Assert.Single(withItem!.Items);
        Assert.Equal("Tanpa es", withItem.Items[0].Note);
        Assert.Equal(RestaurantConstants.KitchenDraft, withItem.Items[0].KitchenStatus);

        var itemId = withItem.Items[0].Id;

        var kitchenResponse = await kasir.PostAsync(
            $"/api/restaurant/orders/{opened.Id}/send-to-kitchen",
            null);
        Assert.Equal(HttpStatusCode.OK, kitchenResponse.StatusCode);

        var queue = await kasir.GetFromJsonAsync<List<KitchenQueueOrderDto>>(
            "/api/restaurant/kitchen");
        Assert.NotNull(queue);
        Assert.Single(queue!);
        Assert.Single(queue[0].Items);
        Assert.Equal(RestaurantConstants.KitchenQueued, queue[0].Items[0].KitchenStatus);

        var editSentItem = await kasir.PutAsJsonAsync(
            $"/api/restaurant/orders/{opened.Id}/items/{itemId}",
            new { qty = 3, note = "ubah" });
        Assert.Equal(HttpStatusCode.Conflict, editSentItem.StatusCode);
        Assert.Contains(
            "RESTAURANT_ITEM_ALREADY_SENT",
            await editSentItem.Content.ReadAsStringAsync());

        var preparing = await kasir.PostAsJsonAsync(
            $"/api/restaurant/kitchen/items/{itemId}/status",
            new { status = RestaurantConstants.KitchenPreparing });
        Assert.Equal(HttpStatusCode.OK, preparing.StatusCode);

        var invalidSkip = await kasir.PostAsJsonAsync(
            $"/api/restaurant/kitchen/items/{itemId}/status",
            new { status = RestaurantConstants.KitchenServed });
        Assert.Equal(HttpStatusCode.Conflict, invalidSkip.StatusCode);

        var ready = await kasir.PostAsJsonAsync(
            $"/api/restaurant/kitchen/items/{itemId}/status",
            new { status = RestaurantConstants.KitchenReady });
        Assert.Equal(HttpStatusCode.OK, ready.StatusCode);

        var served = await kasir.PostAsJsonAsync(
            $"/api/restaurant/kitchen/items/{itemId}/status",
            new { status = RestaurantConstants.KitchenServed });
        Assert.Equal(HttpStatusCode.OK, served.StatusCode);

        var emptyQueue = await kasir.GetFromJsonAsync<List<KitchenQueueOrderDto>>(
            "/api/restaurant/kitchen");
        Assert.Empty(emptyQueue!);

        var tables = await kasir.GetFromJsonAsync<List<RestaurantTableDto>>(
            "/api/restaurant/tables");
        Assert.NotNull(tables);
        var occupiedTable = tables!.Single();
        Assert.Equal("occupied", occupiedTable.Status);
        Assert.Equal(opened.Id, occupiedTable.OpenOrderId);
    }

    [Fact]
    public async Task RestaurantOrder_CanCloseOnlyWithMatchingPaidTransaction()
    {
        await using var factory = new RestaurantApiFactory();
        await EnableFoodBeverageAsync(factory);
        var product = await SeedProductAsync(factory);

        using var owner = await CreateTenantClientAsync(factory, "owner", "owner123");
        using var kasir = await CreateTenantClientAsync(factory, "kasir", "kasir123");

        var table = await CreateTableAsync(owner, "B1", "Meja B1");
        var order = await OpenOrderAsync(kasir, table.Id);

        var add = await kasir.PostAsJsonAsync(
            $"/api/restaurant/orders/{order.Id}/items",
            new { productId = product.Id, qty = 2, note = "Pedas sedang" });
        Assert.Equal(HttpStatusCode.OK, add.StatusCode);

        var pendingTransactionId = await SeedPendingTransactionAsync(factory, product, 2);
        var closePending = await kasir.PostAsJsonAsync(
            $"/api/restaurant/orders/{order.Id}/close",
            new { transactionId = pendingTransactionId });
        Assert.Equal(HttpStatusCode.Conflict, closePending.StatusCode);
        Assert.Contains(
            "RESTAURANT_TRANSACTION_NOT_PAID",
            await closePending.Content.ReadAsStringAsync());

        var paidTransactionId = await SeedPaidTransactionAsync(
            factory,
            product,
            qty: 2);

        var closePaid = await kasir.PostAsJsonAsync(
            $"/api/restaurant/orders/{order.Id}/close",
            new { transactionId = paidTransactionId });
        Assert.Equal(HttpStatusCode.OK, closePaid.StatusCode);

        var closed = await closePaid.Content.ReadFromJsonAsync<RestaurantOrderDto>();
        Assert.Equal(RestaurantConstants.OrderClosed, closed!.Status);
        Assert.Equal(paidTransactionId, closed.TransactionId);

        var repeatClose = await kasir.PostAsJsonAsync(
            $"/api/restaurant/orders/{order.Id}/close",
            new { transactionId = paidTransactionId });
        Assert.Equal(HttpStatusCode.OK, repeatClose.StatusCode);

        var tables = await kasir.GetFromJsonAsync<List<RestaurantTableDto>>(
            "/api/restaurant/tables");
        Assert.Equal("available", tables!.Single().Status);
    }

    [Fact]
    public async Task RestaurantOrder_CloseRejectsMismatchedPaidTransaction()
    {
        await using var factory = new RestaurantApiFactory();
        await EnableFoodBeverageAsync(factory);
        var productA = await SeedProductAsync(factory, "FNB-A", "Es Kopi", 18000m);
        var productB = await SeedProductAsync(factory, "FNB-B", "Teh", 12000m);

        using var owner = await CreateTenantClientAsync(factory, "owner", "owner123");
        using var kasir = await CreateTenantClientAsync(factory, "kasir", "kasir123");

        var table = await CreateTableAsync(owner, "C1", "Meja C1");
        var order = await OpenOrderAsync(kasir, table.Id);

        await kasir.PostAsJsonAsync(
            $"/api/restaurant/orders/{order.Id}/items",
            new { productId = productA.Id, qty = 1, note = "" });

        var paidTransactionId = await SeedPaidTransactionAsync(
            factory,
            productB,
            qty: 1);

        var close = await kasir.PostAsJsonAsync(
            $"/api/restaurant/orders/{order.Id}/close",
            new { transactionId = paidTransactionId });

        Assert.Equal(HttpStatusCode.Conflict, close.StatusCode);
        Assert.Contains(
            "RESTAURANT_TRANSACTION_MISMATCH",
            await close.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task RestaurantOrder_CancelRequiresAdminAndReason()
    {
        await using var factory = new RestaurantApiFactory();
        await EnableFoodBeverageAsync(factory);

        using var owner = await CreateTenantClientAsync(factory, "owner", "owner123");
        using var kasir = await CreateTenantClientAsync(factory, "kasir", "kasir123");

        var table = await CreateTableAsync(owner, "D1", "Meja D1");
        var order = await OpenOrderAsync(kasir, table.Id);

        var kasirCancel = await kasir.PostAsJsonAsync(
            $"/api/restaurant/orders/{order.Id}/cancel",
            new { reason = "Customer batal." });
        Assert.Equal(HttpStatusCode.Forbidden, kasirCancel.StatusCode);

        var invalidReason = await owner.PostAsJsonAsync(
            $"/api/restaurant/orders/{order.Id}/cancel",
            new { reason = "x" });
        Assert.Equal(HttpStatusCode.BadRequest, invalidReason.StatusCode);

        var cancelledResponse = await owner.PostAsJsonAsync(
            $"/api/restaurant/orders/{order.Id}/cancel",
            new { reason = "Customer pindah lokasi." });
        Assert.Equal(HttpStatusCode.OK, cancelledResponse.StatusCode);

        var cancelled = await cancelledResponse.Content.ReadFromJsonAsync<RestaurantOrderDto>();
        Assert.Equal(RestaurantConstants.OrderCancelled, cancelled!.Status);
        Assert.Equal("Customer pindah lokasi.", cancelled.CancellationReason);
    }

    [Fact]
    public async Task DedicatedKitchenOperator_SeesOnlyPriceFreeAssignedTicketsAndCanAdvanceItem()
    {
        await using var factory = new RestaurantApiFactory();
        await EnableFoodBeverageAsync(factory);
        var product = await SeedProductAsync(factory);
        using var owner = await CreateTenantClientAsync(factory, "owner", "owner123");
        var table = await CreateTableAsync(owner, "K1", "Kitchen QA Table");
        var order = await OpenOrderAsync(owner, table.Id);
        var added = await owner.PostAsJsonAsync($"/api/restaurant/orders/{order.Id}/items",
            new { productId = product.Id, qty = 2, note = "No peanuts" });
        Assert.Equal(HttpStatusCode.OK, added.StatusCode);
        var withItem = (await added.Content.ReadFromJsonAsync<RestaurantOrderDto>())!;
        var itemId = Assert.Single(withItem.Items).Id;
        Assert.Equal(HttpStatusCode.OK, (await owner.PostAsync(
            $"/api/restaurant/orders/{order.Id}/send-to-kitchen", null)).StatusCode);

        var staffResponse = await owner.PostAsJsonAsync("/api/users", new
        {
            nama = "Kitchen QA Operator", username = "qa.kitchen.operator",
            password = "KitchenQa123!", role = "dapur"
        });
        Assert.Equal(HttpStatusCode.OK, staffResponse.StatusCode);
        var staff = (await staffResponse.Content.ReadFromJsonAsync<NeverfadePos.Api.DTOs.User.UserDto>())!;
        using var kitchen = await CreateTenantClientAsync(factory,
            "qa.kitchen.operator", "KitchenQa123!");

        var context = await kitchen.GetFromJsonAsync<NeverfadePos.Api.DTOs.Tenant.TenantContextDto>(
            "/api/tenant/context");
        Assert.Equal("dapur", context!.Role);
        Assert.Contains("restaurant.kitchen.operate", context.EffectivePermissions);
        Assert.DoesNotContain("pos.sell", context.EffectivePermissions);
        Assert.DoesNotContain("finance.read", context.EffectivePermissions);

        var tickets = await kitchen.GetAsync("/api/restaurant/kitchen/operator");
        Assert.Equal(HttpStatusCode.OK, tickets.StatusCode);
        var rawQueue = await tickets.Content.ReadAsStringAsync();
        Assert.DoesNotContain("hargaJual", rawQueue, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("subtotal", rawQueue, StringComparison.OrdinalIgnoreCase);
        var queue = await tickets.Content.ReadFromJsonAsync<List<KitchenOperatorOrderDto>>();
        Assert.Equal(order.Id, Assert.Single(queue!).OrderId);
        Assert.Equal("No peanuts", Assert.Single(queue![0].Items).Note);

        var advancing = await kitchen.PostAsJsonAsync(
            $"/api/restaurant/kitchen/operator/items/{itemId}/status",
            new { status = RestaurantConstants.KitchenPreparing });
        Assert.Equal(HttpStatusCode.OK, advancing.StatusCode);
        Assert.DoesNotContain("hargaJual", await advancing.Content.ReadAsStringAsync(),
            StringComparison.OrdinalIgnoreCase);
        var after = await advancing.Content.ReadFromJsonAsync<KitchenOperatorItemDto>();
        Assert.Equal(RestaurantConstants.KitchenPreparing, after!.KitchenStatus);

        foreach (var path in new[] {
            "/api/products", "/api/transactions", "/api/restaurant/tables",
            "/api/restaurant/orders/open", "/api/restaurant/kitchen",
            "/api/laundry/work-orders", "/api/users", "/api/laporan/summary" })
            Assert.Equal(HttpStatusCode.Forbidden, (await kitchen.GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await kitchen.PostAsJsonAsync(
            "/api/restaurant/orders", new { tableId = table.Id })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await kitchen.PostAsJsonAsync(
            $"/api/restaurant/kitchen/items/{itemId}/status", new { status = "ready" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await kitchen.GetAsync("/api/outlets")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await kitchen.GetAsync("/api/auth/me")).StatusCode);

        var branch = await owner.PostAsJsonAsync("/api/outlets", new
        { code = "K-OTHER", name = "Other kitchen", address = "", phone = "", isDefault = false });
        Assert.Equal(HttpStatusCode.OK, branch.StatusCode);
        var branchId = (await branch.Content.ReadFromJsonAsync<NeverfadePos.Api.DTOs.Outlet.OutletDto>())!.Id;
        kitchen.DefaultRequestHeaders.Add("X-Outlet-Id", branchId.ToString());
        Assert.Equal(HttpStatusCode.Forbidden, (await kitchen.GetAsync(
            "/api/restaurant/kitchen/operator")).StatusCode);

        var changeRole = await owner.PutAsJsonAsync($"/api/users/{staff.Id}", new
        { nama = staff.Nama, username = staff.Username, role = "kasir", active = true, password = "" });
        Assert.Equal(HttpStatusCode.OK, changeRole.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await kitchen.GetAsync(
            "/api/tenant/context")).StatusCode);
    }

    [Fact]
    public async Task Restaurant_OutletTablesOrdersAndKitchen_AreIsolatedBySelectionAndAssignment()
    {
        await using var factory = new RestaurantApiFactory();
        await EnableFoodBeverageAsync(factory);
        var product = await SeedProductAsync(factory);
        using var owner = await CreateTenantClientAsync(factory, "owner", "owner123");
        using var cashier = await CreateTenantClientAsync(factory, "kasir", "kasir123");

        var mainTable = await CreateTableAsync(owner, "S1-A1", "Main A1");
        var response = await owner.PostAsJsonAsync("/api/outlets", new
        {
            code = "S1-BRANCH", name = "Branch", address = "", phone = "", isDefault = false
        });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var branchId = (await response.Content.ReadFromJsonAsync<NeverfadePos.Api.DTOs.Outlet.OutletDto>())!.Id;
        owner.DefaultRequestHeaders.Add("X-Outlet-Id", branchId.ToString());
        var branchTable = await CreateTableAsync(owner, "S1-A1", "Branch A1");
        Assert.NotEqual(mainTable.Id, branchTable.Id);
        var branchOrder = await OpenOrderAsync(owner, branchTable.Id);
        var item = new { productId = product.Id, qty = 1, note = "" };
        var blocked = await owner.PostAsJsonAsync($"/api/restaurant/orders/{branchOrder.Id}/items", item);
        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
        Assert.Contains("RESTAURANT_STOCK_INSUFFICIENT", await blocked.Content.ReadAsStringAsync());
        var stock = await owner.PostAsJsonAsync("/api/stock-history", new
        { produkId = product.Id, tipe = "masuk", jumlah = 10, keterangan = "Branch fixture stock" });
        Assert.Equal(HttpStatusCode.OK, stock.StatusCode);
        var add = await owner.PostAsJsonAsync($"/api/restaurant/orders/{branchOrder.Id}/items", item);
        Assert.Equal(HttpStatusCode.OK, add.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await owner.PostAsync(
            $"/api/restaurant/orders/{branchOrder.Id}/send-to-kitchen", null)).StatusCode);
        var branchQueue = await owner.GetFromJsonAsync<List<KitchenQueueOrderDto>>("/api/restaurant/kitchen");
        Assert.Single(branchQueue!);
        Assert.Equal(branchOrder.Id, branchQueue![0].OrderId);
        var branchTables = await owner.GetFromJsonAsync<List<RestaurantTableDto>>("/api/restaurant/tables");
        Assert.Single(branchTables!);
        Assert.Equal(branchTable.Id, branchTables![0].Id);

        owner.DefaultRequestHeaders.Remove("X-Outlet-Id");
        var mainTables = await owner.GetFromJsonAsync<List<RestaurantTableDto>>("/api/restaurant/tables");
        Assert.Single(mainTables!);
        Assert.Equal(mainTable.Id, mainTables![0].Id);
        Assert.Empty((await owner.GetFromJsonAsync<List<KitchenQueueOrderDto>>("/api/restaurant/kitchen"))!);
        Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync(
            $"/api/restaurant/orders/{branchOrder.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await cashier.PostAsJsonAsync(
            "/api/restaurant/orders", new { tableId = branchTable.Id })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await cashier.GetAsync(
            $"/api/restaurant/orders/{branchOrder.Id}")).StatusCode);
        cashier.DefaultRequestHeaders.Add("X-Outlet-Id", branchId.ToString());
        Assert.Equal(HttpStatusCode.Forbidden, (await cashier.GetAsync(
            "/api/restaurant/tables")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await cashier.GetAsync(
            "/api/restaurant/kitchen")).StatusCode);
    }

    private static async Task<RestaurantTableDto> CreateTableAsync(
        HttpClient owner,
        string code,
        string name)
    {
        var response = await owner.PostAsJsonAsync(
            "/api/restaurant/tables",
            new
            {
                code,
                name,
                capacity = 4,
                active = true,
                sortOrder = 1
            });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<RestaurantTableDto>())!;
    }

    private static async Task<RestaurantOrderDto> OpenOrderAsync(
        HttpClient client,
        Guid tableId)
    {
        var response = await client.PostAsJsonAsync(
            "/api/restaurant/orders",
            new { tableId });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<RestaurantOrderDto>())!;
    }

    private static async Task<HttpClient> CreateTenantClientAsync(
        RestaurantApiFactory factory,
        string username,
        string password)
    {
        var client = factory.CreateClient();
        var response = await client.PostAsJsonAsync(
            "/api/auth/login",
            new { username, password });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var login = await response.Content.ReadFromJsonAsync<LoginResponseDto>();
        Assert.NotNull(login);

        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", login!.Token);

        return client;
    }

    private static async Task EnableFoodBeverageAsync(RestaurantApiFactory factory)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var tenant = await db.Tenants.SingleAsync(x => x.Slug == "warung-lumpia-beef");
        tenant.BusinessType = BusinessTypes.FoodBeverage;
        tenant.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync();
    }

    private static async Task<Product> SeedProductAsync(
        RestaurantApiFactory factory,
        string code = "FNB-001",
        string name = "Es Kopi Susu",
        decimal price = 18000m)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var tenantId = await db.Tenants
            .Where(x => x.Slug == "warung-lumpia-beef")
            .Select(x => x.Id)
            .SingleAsync();

        using var tenantScope = scope.ServiceProvider
            .GetRequiredService<ITrustedTenantExecutionScope>()
            .Begin(tenantId, "seed-fnb-product");

        var existing = await db.Products.SingleOrDefaultAsync(x => x.Kode == code);
        if (existing is not null)
        {
            return existing;
        }

        var product = new Product
        {
            TenantId = tenantId,
            Kode = code,
            Barcode = $"BAR-{code}",
            Nama = name,
            Kategori = "Minuman",
            HargaModal = price / 2m,
            HargaJual = price,
            Stok = 100,
            Supplier = "QA",
            Satuan = "pcs",
            Deskripsi = "F&B QA"
        };

        db.Products.Add(product);
        await db.SaveChangesAsync();
        return product;
    }

    private static async Task<Guid> SeedPaidTransactionAsync(
        RestaurantApiFactory factory,
        Product product,
        int qty)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var tenantId = await db.Tenants
            .Where(x => x.Slug == "warung-lumpia-beef")
            .Select(x => x.Id)
            .SingleAsync();

        var kasirId = await db.Users
            .IgnoreQueryFilters()
            .Where(x => x.TenantId == tenantId && x.Role == "kasir")
            .Select(x => x.Id)
            .SingleAsync();

        using var tenantScope = scope.ServiceProvider
            .GetRequiredService<ITrustedTenantExecutionScope>()
            .Begin(tenantId, "seed-fnb-paid-transaction");

        var subtotal = product.HargaJual * qty;
        var outletId = await db.Outlets.Where(x => x.IsDefault)
            .Select(x => x.Id).SingleAsync();
        var transaction = new Transaction
        {
            TenantId = tenantId,
            OutletId = outletId,
            NoTrx = $"TRX-FNB-PAID-{Guid.NewGuid():N}",
            Kasir = "Kasir QA",
            KasirId = kasirId,
            Subtotal = subtotal,
            Total = subtotal,
            MetodePembayaran = "tunai",
            Dibayar = subtotal,
            Kembalian = 0,
            Status = TransactionStatuses.Paid,
            FinalizedAt = DateTime.UtcNow
        };

        db.Transactions.Add(transaction);
        db.TransactionItems.Add(new TransactionItem
        {
            TenantId = tenantId,
            TransactionId = transaction.Id,
            ProductId = product.Id,
            Nama = product.Nama,
            HargaJual = product.HargaJual,
            Qty = qty,
            Subtotal = subtotal
        });

        await db.SaveChangesAsync();
        return transaction.Id;
    }

    private static async Task<Guid> SeedPendingTransactionAsync(
        RestaurantApiFactory factory,
        Product product,
        int qty)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var tenantId = await db.Tenants
            .Where(x => x.Slug == "warung-lumpia-beef")
            .Select(x => x.Id)
            .SingleAsync();

        var kasirId = await db.Users
            .IgnoreQueryFilters()
            .Where(x => x.TenantId == tenantId && x.Role == "kasir")
            .Select(x => x.Id)
            .SingleAsync();

        using var tenantScope = scope.ServiceProvider
            .GetRequiredService<ITrustedTenantExecutionScope>()
            .Begin(tenantId, "seed-fnb-pending-transaction");

        var subtotal = product.HargaJual * qty;
        var outletId = await db.Outlets.Where(x => x.IsDefault)
            .Select(x => x.Id).SingleAsync();
        var transaction = new Transaction
        {
            TenantId = tenantId,
            OutletId = outletId,
            NoTrx = $"TRX-FNB-PENDING-{Guid.NewGuid():N}",
            Kasir = "Kasir QA",
            KasirId = kasirId,
            Subtotal = subtotal,
            Total = subtotal,
            MetodePembayaran = "QRIS",
            Dibayar = 0,
            Kembalian = 0,
            Status = TransactionStatuses.PendingPayment,
            FinalizedAt = null
        };

        db.Transactions.Add(transaction);
        db.TransactionItems.Add(new TransactionItem
        {
            TenantId = tenantId,
            TransactionId = transaction.Id,
            ProductId = product.Id,
            Nama = product.Nama,
            HargaJual = product.HargaJual,
            Qty = qty,
            Subtotal = subtotal
        });

        await db.SaveChangesAsync();
        return transaction.Id;
    }

    private sealed class RestaurantApiFactory : WebApplicationFactory<Program>
    {
        private const string TenantKey =
            "restaurant-tenant-test-key-123456789012345678901234";
        private const string PlatformKey =
            "restaurant-platform-test-key-12345678901234567890";
        private readonly string _databaseName =
            $"restaurant-api-{Guid.NewGuid():N}";

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Development");

            var config = new Dictionary<string, string?>
            {
                ["ConnectionStrings:DefaultConnection"] =
                    "Host=localhost;Database=test;Username=test;Password=test",
                ["Jwt:Key"] = TenantKey,
                ["Jwt:Issuer"] = "NeverfadePos.Restaurant.Test",
                ["Jwt:Audience"] = "NeverfadePos.Restaurant.Test.Client",
                ["PlatformJwt:Key"] = PlatformKey,
                ["PlatformJwt:Issuer"] = "NeverfadePos.Platform.Restaurant.Test",
                ["PlatformJwt:Audience"] = "NeverfadePos.Platform.Restaurant.Test.Client",
                ["Payments:Mode"] = "Disabled",
                ["PlatformBootstrap:Enabled"] = "false"
            };

            foreach (var item in config)
            {
                builder.UseSetting(item.Key, item.Value);
            }

            builder.ConfigureAppConfiguration(
                (_, configuration) =>
                    configuration.AddInMemoryCollection(config));

            builder.ConfigureServices(services =>
            {
                services.RemoveAll<AppDbContext>();
                services.RemoveAll<DbContextOptions<AppDbContext>>();
                services.RemoveAll<IDbContextOptionsConfiguration<AppDbContext>>();

                services.AddDbContext<AppDbContext>(options =>
                    options.UseInMemoryDatabase(_databaseName));
            });
        }
    }
}
