using System;
using System.Collections.Generic;
using System.Linq;
using FirstBlockChain.Services;

namespace FirstBlockChain.Models;

public class Mempool
{
    public const int MaxPendingOutgoingPerWallet = 3;
    public static readonly TimeSpan PendingLifetime = TimeSpan.FromMinutes(2);

    private readonly List<Transaction> _pending = new List<Transaction>();
    private readonly Dictionary<string, DateTime> _receivedAt = new Dictionary<string, DateTime>(StringComparer.Ordinal);
    private readonly TransactionService _transactionService = new TransactionService();
    private readonly Func<DateTime> _utcNow;
    private readonly object _sync = new object();

    public Mempool(Func<DateTime>? utcNow = null)
    {
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
    }

    public int Count
    {
        get
        {
            lock (_sync)
            {
                RemoveExpiredTransactionsInternal(_utcNow());
                return _pending.Count;
            }
        }
    }

    public IReadOnlyList<Transaction> transactionsPending
    {
        get
        {
            lock (_sync)
            {
                RemoveExpiredTransactionsInternal(_utcNow());
                return _pending.ToList().AsReadOnly();
            }
        }
    }

    public (bool isSuccess, string message) AddTransactionToMempool(Transaction tx)
    {
        return AddTransactionToMempool(tx, null);
    }

    public (bool isSuccess, string message) AddTransactionToMempool(Transaction tx, DateTime? receivedAt)
    {
        if (tx == null)
        {
            return (false, "Transaction cannot be null.");
        }

        lock (_sync)
        {
            var now = _utcNow();
            RemoveExpiredTransactionsInternal(now);

            if (tx.IsCoinbase || tx.From == "Coinbase")
            {
                return (false, "Coinbase transactions are not allowed in the mempool.");
            }

            var validation = _transactionService.ValidateTransaction(tx);
            if (!validation.isValid)
            {
                return (false, $"Transaction invalid: {validation.errorMessage}.");
            }

            if (_pending.Any(x => x.Id == tx.Id))
            {
                return (false, $"Transaction '{tx.Id}' already exists in the mempool.");
            }

            var pendingOutgoing = _pending.Count(x => !x.IsCoinbase && x.From == tx.From);
            if (pendingOutgoing >= MaxPendingOutgoingPerWallet)
            {
                return (false, $"Wallet '{tx.From}' already has {pendingOutgoing} unconfirmed outgoing transactions (limit: {MaxPendingOutgoingPerWallet}).");
            }

            var arrivalTime = receivedAt ?? now;
            if (now - arrivalTime >= PendingLifetime)
            {
                return (false, $"Transaction '{tx.Id}' expired after 2 minutes in the mempool.");
            }

            _pending.Add(tx);
            _receivedAt[tx.Id] = arrivalTime;
            return (true, "Transaction added to the mempool.");
        }
    }

    public List<Transaction> RemoveExpiredTransactions()
    {
        lock (_sync)
        {
            return RemoveExpiredTransactionsInternal(_utcNow());
        }
    }

    public List<(Transaction Transaction, DateTime ReceivedAt)> GetPendingWithReceivedAt()
    {
        lock (_sync)
        {
            var now = _utcNow();
            RemoveExpiredTransactionsInternal(now);
            return _pending
                .Select(t => (t, _receivedAt.TryGetValue(t.Id, out var receivedAt) ? receivedAt : now))
                .ToList();
        }
    }

    public List<Transaction> Peek(int maxCount)
    {
        lock (_sync)
        {
            RemoveExpiredTransactionsInternal(_utcNow());
            return _pending.Take(maxCount).ToList();
        }
    }

    public void RemoveTransactions(List<Transaction> transactionsToRemove)
    {
        lock (_sync)
        {
            var ids = transactionsToRemove.Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
            _pending.RemoveAll(t => ids.Contains(t.Id));
            foreach (var id in ids)
            {
                _receivedAt.Remove(id);
            }
        }
    }

    private List<Transaction> RemoveExpiredTransactionsInternal(DateTime now)
    {
        var expired = _pending
            .Where(t => !_receivedAt.TryGetValue(t.Id, out var receivedAt) || now - receivedAt >= PendingLifetime)
            .ToList();

        foreach (var tx in expired)
        {
            _receivedAt.TryGetValue(tx.Id, out var receivedAt);
            _pending.Remove(tx);
            _receivedAt.Remove(tx.Id);
            Console.WriteLine($"Removed expired transaction '{tx.Id}' from mempool: lifetime of 2 minutes exceeded (arrived at {receivedAt:O}).");
        }

        return expired;
    }
}
