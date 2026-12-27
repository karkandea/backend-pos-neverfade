using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NeverfadePos.Api.Auth;
using NeverfadePos.Api.BusinessModes;
using NeverfadePos.Api.Common;
using NeverfadePos.Api.Data;
using NeverfadePos.Api.DTOs.Salon;
using NeverfadePos.Api.Entities;
using NeverfadePos.Api.Services.Outlet;
using NeverfadePos.Api.Services.Sales;
using NeverfadePos.Api.Services.Salon;

namespace NeverfadePos.Api.Controllers;
[ApiController]
[Authorize(Roles="owner,admin,kasir")]
[RequireOutletScope]
[RequireCapability(TenantCapabilities.Appointments)]
[Route("api/salon/appointments")]
public sealed class SalonAppointmentsController(AppDbContext db,CurrentUser actor,IOutletExecutionContext scope):ControllerBase
{
    private Guid TenantId=>actor.TenantId??throw new UnauthorizedAccessException();
    private Guid ActorId=>actor.UserId??throw new UnauthorizedAccessException();
    private Guid OutletId=>scope.OutletId??throw new UnauthorizedAccessException();
    private static TenantApiException Invalid(string code,string message)=>new(422,code,message);
    private static TenantApiException Conflict(string code,string message)=>new(409,code,message);
    private async Task<(SalonConfiguration Config,string Version,TimeZoneInfo Zone)> Context(CancellationToken ct)
    {
        var outlet=await db.Outlets.AsNoTracking().SingleAsync(x=>x.Id==OutletId && x.Active,ct);
        var zoneId=outlet.TimeZoneId??await db.Tenants.AsNoTracking().Where(x=>x.Id==TenantId).Select(x=>x.TimeZoneId).SingleAsync(ct);
        if(!SalonCalendarRules.SupportedZone(zoneId))
            throw Invalid("SALON_TIME_ZONE_UNSUPPORTED","Booking sementara mengikuti jadwal karyawan WIB.");
        return (SalonConfigurationRules.Read(outlet.SalonConfigurationJson),
            SalonConfigurationRules.Version(outlet.SalonConfigurationJson,zoneId),TimeZoneInfo.FindSystemTimeZoneById(zoneId));
    }

    private static (DateTime Start,DateTime End) DayRange(DateOnly date,TimeZoneInfo zone)=>
        (TimeZoneInfo.ConvertTimeToUtc(date.ToDateTime(TimeOnly.MinValue,DateTimeKind.Unspecified),zone),
         TimeZoneInfo.ConvertTimeToUtc(date.AddDays(1).ToDateTime(TimeOnly.MinValue,DateTimeKind.Unspecified),zone));

    private static void ValidateDate(DateOnly date,TimeZoneInfo zone,bool futureOnly)
    {
        var today=DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow,zone));
        if(date>today.AddDays(90) || date<today.AddDays(futureOnly?0:-365))
            throw Invalid("SALON_DATE_INVALID","Tanggal di luar rentang kalender.");
    }

    private async Task<(SalonSlotView View,Product Product,Karyawan Staff,SalonChair Chair)> Calculate(
        DateOnly date,Guid productId,Guid staffId,Guid chairId,CancellationToken ct,Guid? excludeId=null,bool walkIn=false)
    {
        var (config,version,zone)=await Context(ct);
        ValidateDate(date,zone,true);
        var profile=config.Services.SingleOrDefault(x=>x.ProductId==productId && x.StaffIds.Contains(staffId));
        var chair=config.Chairs.SingleOrDefault(x=>x.Id==chairId && x.Active);
        var product=await db.Products.AsNoTracking().SingleOrDefaultAsync(x=>x.Id==productId && x.Active &&
            x.Type==ProductTypes.Service && !x.TracksStock && x.HargaJual>=0,ct);
        var staff=await db.Karyawans.AsNoTracking().SingleOrDefaultAsync(x=>x.Id==staffId && x.Status=="aktif",ct);
        if(profile is null || chair is null || product is null || staff is null)
            throw Invalid("SALON_RESOURCE_INVALID","Jasa, stylist atau kursi tidak tersedia pada outlet ini.");
        var weekly=await db.EmployeeWeeklySchedules.AsNoTracking().SingleOrDefaultAsync(x=>x.KaryawanId==staffId &&
            x.DayOfWeek==(int)date.DayOfWeek,ct);
        var exception=await db.EmployeeScheduleExceptions.AsNoTracking().SingleOrDefaultAsync(x=>x.KaryawanId==staffId && x.Date==date,ct);
        var (from,to)=DayRange(date,zone);
        // Staff conflicts are tenant-wide, whereas chairs are scoped to their outlet.
        // Return only slot times, never another outlet's customer or appointment details.
        var occupied=await db.SalonAppointments.AsNoTracking().Where(x=>x.TenantId==TenantId && (x.Status=="booked" || x.Status=="in_service" || x.Status=="completed") && (!excludeId.HasValue || x.Id!=excludeId.Value) &&
            x.StartUtc<to && (x.Status=="in_service" || x.BlockedUntilUtc>from) &&
            (x.StaffId==staffId || x.OutletId==OutletId && x.ChairId==chairId)).ToListAsync(ct);
        var now=DateTime.UtcNow;
        var slots=SalonCalendarRules.Slots(date,zone,profile,weekly,exception,now,occupied);
        if(walkIn) slots=slots.Take(1).ToList();
        return (new(version,zone.Id,product.HargaJual,slots),product,staff,chair);
    }

    [HttpGet("slots")]
    public async Task<IActionResult> Slots([FromQuery] DateOnly date,[FromQuery] Guid productId,
        [FromQuery] Guid staffId,[FromQuery] Guid chairId,CancellationToken ct)
        =>Ok((await Calculate(date,productId,staffId,chairId,ct)).View);

    private static object QueueReceipt(SalonWaitlistEntry x)=>new {x.Id,x.RequestId,x.ProductId,x.CustomerId,
        x.ProductName,x.CustomerName,x.Date,x.Status,x.AppointmentId,x.CreatedAt};

    [HttpGet("waitlist")]
    public async Task<IActionResult> Waitlist([FromQuery] DateOnly date,CancellationToken ct)
    {
        var (config,_,zone)=await Context(ct);
        ValidateDate(date,zone,false);
        var rows=await db.SalonWaitlist.AsNoTracking().Where(x=>x.TenantId==TenantId && x.OutletId==OutletId && x.Date==date)
            .OrderBy(x=>x.CreatedAt).ThenBy(x=>x.Id).ToListAsync(ct);
        return Ok(rows.Select(QueueReceipt));
    }

    [HttpPost("waitlist")]
    public async Task<IActionResult> JoinWaitlist(JoinSalonWaitlist request,CancellationToken ct)
    {
        if(request.RequestId==Guid.Empty || request.CustomerId==Guid.Empty)
            throw Invalid("SALON_REQUEST_INVALID","Referensi antrean dan pelanggan wajib.");
        await using var tx=db.Database.IsRelational()?await db.Database.BeginTransactionAsync(ct):null;
        await TenantStockLock.AcquireAsync(db,TenantId,ct);
        var previous=await db.SalonWaitlist.AsNoTracking().SingleOrDefaultAsync(x=>x.TenantId==TenantId && x.RequestId==request.RequestId,ct);
        if(previous is not null)
        {
            if(previous.OutletId!=OutletId || previous.CreatedBy!=ActorId || previous.ProductId!=request.ProductId || previous.CustomerId!=request.CustomerId)
                throw Conflict("SALON_REQUEST_REUSED","Referensi antrean sudah digunakan.");
            return Ok(QueueReceipt(previous));
        }
        var (config,_,zone)=await Context(ct);
        var today=DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow,zone));
        var product=await db.Products.AsNoTracking().SingleOrDefaultAsync(x=>x.Id==request.ProductId && x.Active &&
            x.Type==ProductTypes.Service && !x.TracksStock && x.HargaJual>=0,ct);
        if(product is null || !config.Services.Any(x=>x.ProductId==request.ProductId))
            throw Invalid("SALON_RESOURCE_INVALID","Jasa tidak tersedia.");
        var customer=await db.Customers.AsNoTracking().SingleOrDefaultAsync(x=>x.Id==request.CustomerId,ct)
            ??throw Invalid("SALON_CUSTOMER_INVALID","Pelanggan tidak ditemukan.");
        if(await db.SalonWaitlist.AnyAsync(x=>x.TenantId==TenantId && x.OutletId==OutletId && x.Date==today &&
            x.CustomerId==customer.Id && x.ProductId==product.Id && x.Status=="waiting",ct))
            throw Conflict("SALON_WAITLIST_DUPLICATE","Pelanggan sudah mengantre untuk jasa ini.");
        var entry=new SalonWaitlistEntry{TenantId=TenantId,OutletId=OutletId,CreatedBy=ActorId,RequestId=request.RequestId,
            Date=today,ProductId=product.Id,CustomerId=customer.Id,ProductName=product.Nama,CustomerName=customer.Nama};
        db.SalonWaitlist.Add(entry);
        db.TenantAuditEvents.Add(new TenantAuditEvent{TenantId=TenantId,ActorUserId=ActorId,EventType="SALON_WAITLIST_JOINED",
            Metadata=JsonSerializer.Serialize(new {entryId=entry.Id,outletId=OutletId})});
        await db.SaveChangesAsync(ct);
        if(tx is not null)await tx.CommitAsync(ct);
        return Ok(QueueReceipt(entry));
    }

    [HttpPost("waitlist/{id:guid}/cancel")]
    public async Task<IActionResult> CancelWaitlist(Guid id,CancellationToken ct)
    {
        await using var tx=db.Database.IsRelational()?await db.Database.BeginTransactionAsync(ct):null;
        await TenantStockLock.AcquireAsync(db,TenantId,ct);
        var entry=await db.SalonWaitlist.SingleOrDefaultAsync(x=>x.TenantId==TenantId && x.OutletId==OutletId && x.Id==id,ct)
            ??throw new TenantApiException(404,"SALON_WAITLIST_NOT_FOUND","Antrean tidak ditemukan.");
        if(entry.Status=="cancelled")return Ok(QueueReceipt(entry));
        if(entry.Status!="waiting")throw Conflict("SALON_WAITLIST_CLOSED","Antrean sudah diproses.");
        entry.Status="cancelled";
        db.TenantAuditEvents.Add(new TenantAuditEvent{TenantId=TenantId,ActorUserId=ActorId,EventType="SALON_WAITLIST_CANCELLED",
            Metadata=JsonSerializer.Serialize(new {entryId=id,outletId=OutletId})});
        await db.SaveChangesAsync(ct);
        if(tx is not null)await tx.CommitAsync(ct);
        return Ok(QueueReceipt(entry));
    }

    [HttpPost("waitlist/{id:guid}/book")]
    public Task<IActionResult> BookWaitlist(Guid id,CreateSalonAppointment request,CancellationToken ct)
        =>CreateCore(request,true,ct,id);

    [HttpGet("walk-in/slots")]
    public async Task<IActionResult> WalkInSlots([FromQuery] Guid productId,[FromQuery] Guid staffId,
        [FromQuery] Guid chairId,CancellationToken ct)
    {
        var (config,_,zone)=await Context(ct);
        var date=DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow,zone));
        return Ok((await Calculate(date,productId,staffId,chairId,ct,walkIn:true)).View);
    }

    private static object Receipt(SalonAppointment x)=>new {x.Id,x.RequestId,x.ProductId,x.StaffId,x.ChairId,x.CustomerId,
        x.ProductName,x.StaffName,x.ChairCode,x.CustomerName,x.StartUtc,x.EndUtc,x.BlockedUntilUtc,
        x.Price,x.Status,x.TransactionId,x.ActualStartUtc,x.ActualEndUtc,x.CancellationReason,x.CancelledAt,x.CreatedAt};

    [HttpGet]
    public async Task<IActionResult> List([FromQuery] DateOnly date,CancellationToken ct)
    {
        var (config,_,zone)=await Context(ct);
        ValidateDate(date,zone,false);
        var (from,to)=DayRange(date,zone);
        var rows=await db.SalonAppointments.AsNoTracking().Where(x=>x.OutletId==OutletId &&
            x.StartUtc<to && (x.BlockedUntilUtc>from || x.Status=="in_service")).OrderBy(x=>x.StartUtc).ThenBy(x=>x.Id).ToListAsync(ct);
        return Ok(new {timeZone=zone.Id,appointments=rows.Select(Receipt).ToList()});
    }

    [HttpPost]
    public Task<IActionResult> Create(CreateSalonAppointment request,CancellationToken ct)=>CreateCore(request,false,ct);

    [HttpPost("walk-in")]
    public Task<IActionResult> WalkIn(CreateSalonAppointment request,CancellationToken ct)=>CreateCore(request,true,ct);

    private async Task<IActionResult> CreateCore(CreateSalonAppointment request,bool walkIn,CancellationToken ct,Guid? queueId=null)
    {
        if(request.RequestId==Guid.Empty || request.CustomerId==Guid.Empty)
            throw Invalid("SALON_REQUEST_INVALID","Referensi booking dan pelanggan wajib.");
        var utc=request.Start.UtcDateTime;
        var payload=JsonSerializer.Serialize(new {
            OutletId,ActorId,request.ProductId,request.StaffId,request.ChairId,request.CustomerId,
            utc,request.ConfigurationVersion,request.ExpectedPrice});
        var hash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(queueId.HasValue?"waitlist:"+queueId.Value.ToString("D")+":"+payload:walkIn?"walk-in:"+payload:payload)));
        await using var tx=db.Database.IsRelational()?await db.Database.BeginTransactionAsync(ct):null;
        await TenantStockLock.AcquireAsync(db,TenantId,ct);
        var previous=await db.SalonAppointments.AsNoTracking().SingleOrDefaultAsync(x=>x.TenantId==TenantId && x.RequestId==request.RequestId,ct);
        if(previous is not null)
        {
            if(previous.OutletId!=OutletId || previous.CreatedBy!=ActorId || previous.RequestHash!=hash)
                throw Conflict("SALON_REQUEST_REUSED","Referensi booking sudah digunakan.");
            return Ok(Receipt(previous));
        }
        SalonWaitlistEntry? queue=null;
        if(queueId.HasValue)
        {
            queue=await db.SalonWaitlist.SingleOrDefaultAsync(x=>x.TenantId==TenantId && x.OutletId==OutletId && x.Id==queueId.Value,ct)
                ??throw new TenantApiException(404,"SALON_WAITLIST_NOT_FOUND","Antrean tidak ditemukan.");
            if(queue.Status!="waiting")throw Conflict("SALON_WAITLIST_CLOSED","Antrean sudah diproses.");
            if(queue.ProductId!=request.ProductId || queue.CustomerId!=request.CustomerId)
                throw Invalid("SALON_WAITLIST_MISMATCH","Jasa dan pelanggan harus sesuai antrean.");
        }
        var (config,_,zone)=await Context(ct);
        var date=DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(utc,zone));
        if(queue is not null && queue.Date!=date)throw Invalid("SALON_DATE_INVALID","Tanggal antrean tidak sesuai.");
        if(walkIn && date!=DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow,zone)))
            throw Invalid("SALON_DATE_INVALID","Walk-in hanya untuk hari ini.");
        var (view,product,staff,chair)=await Calculate(date,request.ProductId,request.StaffId,request.ChairId,ct,walkIn:walkIn);
        if(view.ConfigurationVersion!=request.ConfigurationVersion || view.Price!=request.ExpectedPrice)
            throw Conflict("SALON_QUOTE_STALE","Konfigurasi atau harga berubah. Cek slot kembali.");
        var slot=view.Slots.SingleOrDefault(x=>x.StartUtc==utc);
        if(slot is null)throw Conflict("SALON_SLOT_UNAVAILABLE","Slot tidak tersedia. Pilih alternatif.");
        var customer=await db.Customers.AsNoTracking().SingleOrDefaultAsync(x=>x.Id==request.CustomerId,ct);
        if(customer is null)throw Invalid("SALON_CUSTOMER_INVALID","Pelanggan tidak ditemukan.");
        var appointment=new SalonAppointment{TenantId=TenantId,OutletId=OutletId,CreatedBy=ActorId,
            RequestId=request.RequestId,RequestHash=hash,ProductId=product.Id,StaffId=staff.Id,ChairId=chair.Id,CustomerId=customer.Id,
            ProductName=product.Nama,StaffName=staff.Nama,ChairCode=chair.Code,CustomerName=customer.Nama,
            StartUtc=slot.StartUtc,EndUtc=slot.EndUtc,BlockedUntilUtc=slot.BlockedUntilUtc,Price=view.Price,
            CommissionPercentSnapshot=config.Services.Single(x=>x.ProductId==product.Id).CommissionPercent};
        db.SalonAppointments.Add(appointment);
        if(queue is not null)
        {
            queue.Status="booked";queue.AppointmentId=appointment.Id;
            db.TenantAuditEvents.Add(new TenantAuditEvent{TenantId=TenantId,ActorUserId=ActorId,EventType="SALON_WAITLIST_BOOKED",
                Metadata=JsonSerializer.Serialize(new {entryId=queue.Id,appointmentId=appointment.Id,outletId=OutletId})});
        }
        db.TenantAuditEvents.Add(new TenantAuditEvent{TenantId=TenantId,ActorUserId=ActorId,EventType=walkIn?"SALON_WALK_IN_BOOKED":"SALON_BOOKED",
            Metadata=JsonSerializer.Serialize(new {appointmentId=appointment.Id,outletId=OutletId,appointment.RequestId,
                appointment.StaffId,appointment.ChairId,appointment.StartUtc,appointment.BlockedUntilUtc})});
        await db.SaveChangesAsync(ct);
        if(tx is not null)await tx.CommitAsync(ct);
        return Ok(Receipt(appointment));
    }

    [HttpGet("{id:guid}/reschedule-slots")]
    public async Task<IActionResult> RescheduleSlots(Guid id,[FromQuery] DateOnly date,
        [FromQuery] Guid staffId,[FromQuery] Guid chairId,CancellationToken ct)
    {
        var row=await db.SalonAppointments.AsNoTracking().SingleOrDefaultAsync(x=>x.Id==id && x.TenantId==TenantId && x.OutletId==OutletId,ct)
            ??throw new TenantApiException(404,"SALON_APPOINTMENT_NOT_FOUND","Booking tidak ditemukan.");
        if(row.Status!="booked" || row.StartUtc<=DateTime.UtcNow)
            throw Conflict("SALON_RESCHEDULE_UNAVAILABLE","Booking tidak dapat dijadwal ulang.");
        return Ok((await Calculate(date,row.ProductId,staffId,chairId,ct,id)).View);
    }

    [HttpPost("{id:guid}/reschedule")]
    public async Task<IActionResult> Reschedule(Guid id,RescheduleSalonAppointment request,CancellationToken ct)
    {
        if(request.RequestId==Guid.Empty)
            throw Invalid("SALON_REQUEST_INVALID","Referensi jadwal ulang wajib.");
        var utc=request.Start.UtcDateTime;
        var hash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new {
            Operation="reschedule",id,OutletId,ActorId,request.StaffId,request.ChairId,
            utc,request.ConfigurationVersion,request.ExpectedPrice}))));
        await using var tx=db.Database.IsRelational()?await db.Database.BeginTransactionAsync(ct):null;
        await TenantStockLock.AcquireAsync(db,TenantId,ct);
        var previous=await db.SalonAppointments.AsNoTracking().SingleOrDefaultAsync(x=>x.TenantId==TenantId && x.RequestId==request.RequestId,ct);
        if(previous is not null)
        {
            if(previous.OutletId!=OutletId || previous.CreatedBy!=ActorId || previous.RequestHash!=hash)
                throw Conflict("SALON_REQUEST_REUSED","Referensi booking sudah digunakan.");
            return Ok(Receipt(previous));
        }
        var row=await db.SalonAppointments.SingleOrDefaultAsync(x=>x.Id==id && x.TenantId==TenantId && x.OutletId==OutletId,ct)
            ??throw new TenantApiException(404,"SALON_APPOINTMENT_NOT_FOUND","Booking tidak ditemukan.");
        if(row.Status!="booked" || row.StartUtc<=DateTime.UtcNow)
            throw Conflict("SALON_RESCHEDULE_UNAVAILABLE","Booking tidak dapat dijadwal ulang.");
        var (config,_,zone)=await Context(ct);
        var date=DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(utc,zone));
        var (view,product,staff,chair)=await Calculate(date,row.ProductId,request.StaffId,request.ChairId,ct,id);
        if(view.ConfigurationVersion!=request.ConfigurationVersion || view.Price!=request.ExpectedPrice)
            throw Conflict("SALON_QUOTE_STALE","Konfigurasi atau harga berubah. Cek slot kembali.");
        var slot=view.Slots.SingleOrDefault(x=>x.StartUtc==utc)
            ??throw Conflict("SALON_SLOT_UNAVAILABLE","Slot tidak tersedia. Pilih alternatif.");
        if(row.StartUtc==slot.StartUtc && row.StaffId==staff.Id && row.ChairId==chair.Id)
            throw Invalid("SALON_RESCHEDULE_UNCHANGED","Pilih jadwal atau sumber daya yang berbeda.");
        var replacement=new SalonAppointment{TenantId=TenantId,OutletId=OutletId,CreatedBy=ActorId,
            RequestId=request.RequestId,RequestHash=hash,ProductId=product.Id,StaffId=staff.Id,ChairId=chair.Id,CustomerId=row.CustomerId,
            ProductName=product.Nama,StaffName=staff.Nama,ChairCode=chair.Code,CustomerName=row.CustomerName,
            StartUtc=slot.StartUtc,EndUtc=slot.EndUtc,BlockedUntilUtc=slot.BlockedUntilUtc,Price=view.Price,
            CommissionPercentSnapshot=config.Services.Single(x=>x.ProductId==product.Id).CommissionPercent};
        row.Status="rescheduled";
        db.SalonAppointments.Add(replacement);
        db.TenantAuditEvents.Add(new TenantAuditEvent{TenantId=TenantId,ActorUserId=ActorId,EventType="SALON_RESCHEDULED",
            Metadata=JsonSerializer.Serialize(new {appointmentId=id,replacementId=replacement.Id,outletId=OutletId,
                oldStartUtc=row.StartUtc,newStartUtc=replacement.StartUtc,replacement.StaffId,replacement.ChairId,request.RequestId})});
        await db.SaveChangesAsync(ct);
        if(tx is not null)await tx.CommitAsync(ct);
        return Ok(Receipt(replacement));
    }

    [HttpPost("{id:guid}/start")]
    public Task<IActionResult> StartService(Guid id,CancellationToken ct)=>TransitionService(id,true,ct);

    [HttpPost("{id:guid}/complete")]
    public Task<IActionResult> CompleteService(Guid id,CancellationToken ct)=>TransitionService(id,false,ct);

    private async Task<IActionResult> TransitionService(Guid id,bool start,CancellationToken ct)
    {
        await using var tx=db.Database.IsRelational()?await db.Database.BeginTransactionAsync(ct):null;
        await TenantStockLock.AcquireAsync(db,TenantId,ct);
        var row=await db.SalonAppointments.SingleOrDefaultAsync(x=>x.Id==id && x.TenantId==TenantId && x.OutletId==OutletId,ct)
            ??throw new TenantApiException(404,"SALON_APPOINTMENT_NOT_FOUND","Booking tidak ditemukan.");
        var now=DateTime.UtcNow;
        if(start)
        {
            if(row.ActualStartUtc.HasValue && row.Status is "in_service" or "completed")return Ok(Receipt(row));
            if(row.Status!="booked" || now<row.StartUtc || now>=row.EndUtc)
                throw Conflict("SALON_START_UNAVAILABLE","Layanan hanya dapat dimulai dalam waktu booking.");
            if(await db.SalonAppointments.AnyAsync(x=>x.TenantId==TenantId && x.Id!=id &&
                x.Status=="in_service" && (x.StaffId==row.StaffId || x.OutletId==OutletId && x.ChairId==row.ChairId),ct))
                throw Conflict("SALON_RESOURCE_BUSY","Stylist atau kursi masih melayani pelanggan lain.");
            row.ActualStartUtc=now;row.Status="in_service";
        }
        else
        {
            if(row.Status=="completed")return Ok(Receipt(row));
            if(row.Status!="in_service" || !row.ActualStartUtc.HasValue || now<row.ActualStartUtc.Value)
                throw Conflict("SALON_COMPLETE_UNAVAILABLE","Layanan belum dimulai.");
            row.ActualEndUtc=now;row.Status="completed";
        }
        db.TenantAuditEvents.Add(new TenantAuditEvent{TenantId=TenantId,ActorUserId=ActorId,
            EventType=start?"SALON_SERVICE_STARTED":"SALON_SERVICE_COMPLETED",
            Metadata=JsonSerializer.Serialize(new {appointmentId=id,outletId=OutletId,at=now})});
        await db.SaveChangesAsync(ct);
        if(tx is not null)await tx.CommitAsync(ct);
        return Ok(Receipt(row));
    }

    [HttpPost("{id:guid}/cancel")]
    public async Task<IActionResult> Cancel(Guid id,CancelSalonAppointment request,CancellationToken ct)
    {
        var reason=request.Reason?.Trim()??"";
        if(reason.Length<3 || reason.Length>200 || reason.Any(char.IsControl))
            throw Invalid("SALON_CANCEL_REASON","Alasan pembatalan wajib diisi.");
        await using var tx=db.Database.IsRelational()?await db.Database.BeginTransactionAsync(ct):null;
        await TenantStockLock.AcquireAsync(db,TenantId,ct);
        var row=await db.SalonAppointments.SingleOrDefaultAsync(x=>x.Id==id && x.OutletId==OutletId,ct)
            ??throw new TenantApiException(404,"SALON_APPOINTMENT_NOT_FOUND","Booking tidak ditemukan.");
        if(row.Status=="cancelled")
        {
            if(row.CancellationReason!=reason)throw Conflict("SALON_CANCELLED","Booking sudah dibatalkan.");
            return Ok(Receipt(row));
        }
        if(row.Status!="booked" || row.StartUtc<=DateTime.UtcNow)
            throw Conflict("SALON_CANCEL_UNAVAILABLE","Booking yang sudah mulai tidak bisa dibatalkan melalui alur ini.");
        row.Status="cancelled";row.CancellationReason=reason;row.CancelledAt=DateTime.UtcNow;
        db.TenantAuditEvents.Add(new TenantAuditEvent{TenantId=TenantId,ActorUserId=ActorId,EventType="SALON_CANCELLED",
            Metadata=JsonSerializer.Serialize(new {appointmentId=id,outletId=OutletId,reason})});
        await db.SaveChangesAsync(ct);
        if(tx is not null)await tx.CommitAsync(ct);
        return Ok(Receipt(row));
    }
}
