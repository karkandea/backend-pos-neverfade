using NeverfadePos.Api.Common;
namespace NeverfadePos.Api.Entities;

public sealed class SalonAppointment : BaseEntity
{
    public Guid OutletId {get;set;}
    public Guid ProductId {get;set;}
    public Guid StaffId {get;set;}
    public Guid ChairId {get;set;}
    public Guid CustomerId {get;set;}
    public Guid CreatedBy {get;set;}
    public Guid RequestId {get;set;}
    public string RequestHash {get;set;} = "";
    public string ProductName {get;set;} = "";
    public string StaffName {get;set;} = "";
    public string ChairCode {get;set;} = "";
    public string CustomerName {get;set;} = "";
    public DateTime StartUtc {get;set;}
    public DateTime EndUtc {get;set;}
    public DateTime BlockedUntilUtc {get;set;}
    public decimal Price {get;set;}
    public string Status {get;set;} = "booked";
    public decimal? CommissionPercentSnapshot {get;set;}
    public decimal? CommissionAmount {get;set;}
    public Guid? TransactionId {get;set;}
    public string? CheckoutJson {get;set;}
    public DateTime? ActualStartUtc {get;set;}
    public DateTime? ActualEndUtc {get;set;}
    public string? CancellationReason {get;set;}
    public DateTime? CancelledAt {get;set;}
}
