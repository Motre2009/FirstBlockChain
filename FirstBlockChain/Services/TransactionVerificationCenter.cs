using FirstBlockChain.Models;

namespace FirstBlockChain.Services;

public class TransactionVerificationCenter
{
    private sealed class VerificationRecord
    {
        public Transaction Transaction { get; init; } = null!;
        public TransactionVerificationResult Result { get; init; } = null!;
    }

    private readonly TransactionService _transactionService = new();
    private readonly Dictionary<string, VerificationRecord> _records = new(StringComparer.Ordinal);
    private readonly object _sync = new();

    public TransactionVerificationResult SubmitTransaction(BlockChain chain, Transaction transaction)
    {
        if (chain == null)
            throw new ArgumentNullException(nameof(chain));
        if (transaction == null)
            throw new ArgumentNullException(nameof(transaction));
        if (string.IsNullOrWhiteSpace(transaction.Id))
            throw new ArgumentException("Transaction Id is required.", nameof(transaction));

        TransactionVerificationResult result;
        try
        {
            var validation = _transactionService.ValidateTransaction(transaction);
            if (!validation.isValid)
            {
                result = Invalid(transaction.Id, validation.errorMessage);
            }
            else
            {
                try
                {
                    chain.AddTransaction(transaction);
                    result = new TransactionVerificationResult
                    {
                        TransactionId = transaction.Id,
                        IsValid = true
                    };
                }
                catch (Exception ex)
                {
                    var reason = string.IsNullOrWhiteSpace(ex.Message) ? ex.GetType().Name : ex.Message;
                    result = Invalid(transaction.Id, reason);
                }
            }
        }
        catch (Exception ex)
        {
            var reason = string.IsNullOrWhiteSpace(ex.Message) ? ex.GetType().Name : ex.Message;
            result = Invalid(transaction.Id, $"Transaction data is invalid: {reason}");
        }

        lock (_sync)
        {
            _records[transaction.Id] = new VerificationRecord
            {
                Transaction = CloneTransaction(transaction),
                Result = result
            };
        }

        return result;
    }

    public TransactionVerificationResult? VerifyById(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
            return null;

        lock (_sync)
        {
            return _records.TryGetValue(id, out var record) ? record.Result : null;
        }
    }

    public TransactionVerificationReport GetReport()
    {
        lock (_sync)
        {
            var accepted = _records.Values.Count(r => r.Result.IsValid);
            return new TransactionVerificationReport
            {
                TotalChecked = _records.Count,
                Accepted = accepted,
                Rejected = _records.Count - accepted
            };
        }
    }

    private static TransactionVerificationResult Invalid(string id, string reason)
    {
        return new TransactionVerificationResult
        {
            TransactionId = id,
            IsValid = false,
            Reason = string.IsNullOrWhiteSpace(reason) ? "Unknown reason" : reason
        };
    }

    private static Transaction CloneTransaction(Transaction tx)
    {
        return new Transaction()
        {
            Id = tx.Id,
            From = tx.From,
            To = tx.To,
            Amount = tx.Amount,
            SenderPublicKey = tx.SenderPublicKey?.ToArray()!,
            Signature = tx.Signature?.ToArray()!,
            IsCoinbase = tx.IsCoinbase,
            TimeStamp = tx.TimeStamp
        };
    }
}
