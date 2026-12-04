namespace NeverfadePos.Api.DTOs.Laundry;

/// <summary>Work queue without payment, price or unnecessary contact details.</summary>
public sealed class LaundryOperatorOrderDto
{
    public Guid Id { get; set; }
    public List<LaundryBagDto> Bags { get; set; } = [];
    public bool RequiresQualityCheck { get; set; }
    public LaundryQualityCheck? QualityCheck { get; set; }
    public int? ServiceDays { get; set; }
    public string? TimeZone { get; set; }
    public string OrderNumber { get; set; } = string.Empty;
    public string CustomerName { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string Notes { get; set; } = string.Empty;
    public DateTime ReceivedAt { get; set; }
    public DateTime PromisedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public List<LaundryOperatorItemDto> Items { get; set; } = [];

    public static LaundryOperatorOrderDto From(LaundryWorkOrderDto source) => new()
    {
        Id = source.Id, Bags = source.Bags, RequiresQualityCheck = source.RequiresQualityCheck,
        QualityCheck = source.QualityCheck, ServiceDays = source.ServicePlan?.ServiceDays, TimeZone = source.ServicePlan?.TimeZone, OrderNumber = source.OrderNumber,
        CustomerName = source.CustomerName, Status = source.Status,
        Notes = source.Notes, ReceivedAt = source.ReceivedAt,
        PromisedAt = source.PromisedAt, UpdatedAt = source.UpdatedAt,
        Items = source.Items.Where(x => !x.IsPackageFee).Select(LaundryOperatorItemDto.From).ToList()
    };
}

public sealed class LaundryOperatorItemDto
{
    public string? IntakeCondition { get; set; }
    public string Nama { get; set; } = string.Empty;
    public string Unit { get; set; } = string.Empty;
    public decimal Quantity { get; set; }

    public static LaundryOperatorItemDto From(LaundryWorkOrderItemDto source) => new()
    {
        IntakeCondition = source.IntakeCondition, Nama = source.Nama, Unit = source.Unit, Quantity = source.Quantity
    };
}
