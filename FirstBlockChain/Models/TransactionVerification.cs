namespace FirstBlockChain.Models;

public class TransactionVerificationResult
{
    public string TransactionId { get; init; } = "";
    public bool IsValid { get; init; }
    public string Reason { get; init; } = "";
    public string Status => IsValid ? "Valid" : "Invalid";
}

public class TransactionVerificationReport
{
    public int TotalChecked { get; init; }
    public int Accepted { get; init; }
    public int Rejected { get; init; }
}
