namespace NeverfadePos.Api.DTOs.Salon;
public sealed record PrepareSalonCheckout(Guid RequestId,decimal Cash);
public sealed record ResolveSalonCheckout(Guid RequestId,bool CashReceived,string? Reason);
public sealed record SalonCheckoutAttempt(Guid RequestId,Guid ActorId,Guid ShiftId,decimal Cash,DateTime PreparedAt,
    DateTime? ConfirmedAt=null,Guid? TransactionId=null);
