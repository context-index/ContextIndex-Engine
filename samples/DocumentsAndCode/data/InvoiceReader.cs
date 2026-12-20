namespace Billing;

/// <summary>Reads the lines of an invoice export.</summary>
public sealed class InvoiceReader
{
    /// <summary>Returns the number of the invoice on a line such as "Invoice 2026-0042".</summary>
    public string ReadInvoiceNumber(string line) => line[(line.LastIndexOf(' ') + 1)..];

    /// <summary>Returns the total of an invoice in cents.</summary>
    public long ReadTotalInCents(string amount) => (long)(decimal.Parse(amount) * 100);
}
