using NeverfadePos.Api.Common;
namespace NeverfadePos.Api.Entities;
public sealed class SalonWaitlistEntry : BaseEntity
{
    public Guid OutletId {get;set;}
    public Guid ProductId {get;set;}
    public Guid CustomerId {get;set;}
    public Guid CreatedBy {get;set;}
    public Guid RequestId {get;set;}
    public Guid? AppointmentId {get;set;}
    public DateOnly Date {get;set;}
    public string Status {get;set;} = "waiting";
    public string ProductName {get;set;} = "";
    public string CustomerName {get;set;} = "";
}
