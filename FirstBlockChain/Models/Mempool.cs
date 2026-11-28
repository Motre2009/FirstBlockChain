using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Security.AccessControl;
using System.Text;
using System.Threading.Tasks;
using FirstBlockChain.Services;

namespace FirstBlockChain.Models;

public class Mempool
{
    private readonly List<Transaction> _pending  = new List<Transaction>();
    private readonly TransactionService _transactionService = new TransactionService();

    public int Count => _pending.Count;
    public IReadOnlyList<Transaction> transactionsPending => _pending.AsReadOnly();

    public (bool isSuccess, string message) AddTransactionToMempool(Transaction tx)
    {
        if (tx.IsCoinbase || tx.From == "Coinbase")
        {
            return (false, "Coinbase transactions are not allowed in the mempool.");
        }

        if (!_transactionService.ValidateTransaction(tx).isValid) 
        {
            return (false, "Transaction invalid.");
        }

        if (_pending.Any(x => x.Id == tx.Id))
        {
            return (false, "Transaction already exists in the mempool.");
        }

        _pending.Add(tx);
        return (true, "Transaction added to the mempool.");
    }

    public List<Transaction> Peek(int maxCount) 
    {
        return _pending.Take(maxCount).ToList();
    }

    public void RemoveTransactions(List<Transaction> transactionsToRemove)
    {
        var ids = transactionsToRemove.Select(t => t.Id).ToHashSet();
        _pending.RemoveAll(t => ids.Contains(t.Id));
    }
}
