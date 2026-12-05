namespace NeverfadePos.Api.DTOs.Laporan;

public sealed class LaporanSummaryDto
{
    public decimal Omzet { get; set; }
    public decimal LaundryDepositsApplied { get; set; }
    public decimal LaundryDepositsReceived { get; set; }
    public decimal LaundryDepositsRefunded { get; set; }
    public decimal LaundryDepositLiability { get; set; }
    public int LaundryDepositOutstandingCount { get; set; }
    public DateTime LaundryDepositBalanceAsOf { get; set; }
    public decimal LaundrySettlementCash { get; set; }
    public decimal RestaurantRefunds { get; set; }
    public decimal SalesAfterRestaurantRefunds { get; set; }

    public int Transaksi { get; set; }

    public decimal Avg { get; set; }

    public int Pelanggan { get; set; }

    // Never display an invented profit for historical/missing cost snapshots.
    public bool CostIncomplete { get; set; }
    public decimal? EstimatedGrossProfit { get; set; }
}
