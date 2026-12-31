using FirstBlockChain.Models;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Net.Http.Headers;
using System.Text;
using System.Threading.Tasks;
using System.Text.Json;

namespace FirstBlockChain.Services;

public class BlockChain
{
    public List<Block> Chain { get; set; }
    public readonly HashingService _hashingService;
    private readonly MiningService _miningService;
    private readonly TransactionService _transactionService;
    private readonly BalanceService _balanceService;
    public Mempool Mempool { get; private set; } = new Mempool();

    public string FilePath { get; set; }
    public int Difficulty { get; set; }
    public readonly double _targetBlockTime = 5;
    public readonly int _adjustmentInterval = 5;
    public int MaxTransactionsPerBlock { get; private set; } = 2;
    private readonly decimal minerReward = 30;

    public BlockChain(int difficulty)
    {
        _miningService = new MiningService();
        _hashingService = new HashingService();
        _transactionService = new TransactionService();
        _balanceService = new BalanceService();
        Chain = new List<Block>();
        Difficulty = difficulty;
        CreateGenesisBlock();
    }

    public void SaveToFile()
    {
        if (string.IsNullOrWhiteSpace(FilePath)) return;
        try
        {
            var json = JsonSerializer.Serialize(Chain);
            var tempPath = FilePath + ".tmp";
            File.WriteAllText(tempPath, json);
            File.Move(tempPath, FilePath, true);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Could not save blockchain: {ex.Message}");
        }
    }

    public bool LoadFromFile()
    {
        if (string.IsNullOrWhiteSpace(FilePath) || !File.Exists(FilePath)) return false;
        try
        {
            var json = File.ReadAllText(FilePath);
            var loaded = JsonSerializer.Deserialize<List<Block>>(json);

            if (loaded == null || loaded.Count == 0) return false;
            if (loaded[0].Hash != Chain[0].Hash) return false;
            if (!IsChainValid(loaded)) return false;

            Chain = loaded;
            Difficulty = Chain.Last().Difficulty;
            if (Chain.Last().Index % _adjustmentInterval == 0)
                AdjustDifficulty();

            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private void CreateGenesisBlock()
    {
        var genesisBlock = new Block
        {
            Index = 0,
            Author = "System",
            Transactions = new List<Transaction>(),
            PreviousHash = "0",
            Timestamp = DateTime.Parse("01.01.2023 00:00:00")
        };
        genesisBlock.MerkleRoot = _hashingService.ComputeMerkleRoot(genesisBlock.Transactions);
        _miningService.MineBlock(genesisBlock, Difficulty);
        Chain.Add(genesisBlock);
    }

    public (Block data, bool success) MinePending(string minerAddress)
    {
        var batchTransactions = Mempool.Peek(MaxTransactionsPerBlock - 1);
        var transactionCopy = new List<Transaction>(batchTransactions);
        var coinbaseTransaction = Transaction.CreateCoinbaseTransaction(minerAddress, minerReward);
        transactionCopy.Insert(0, coinbaseTransaction);

        var previousBlock = Chain[Chain.Count - 1];
        var newBlock = new Block
        {
            Index = previousBlock.Index + 1,
            Author = minerAddress,
            Transactions = transactionCopy,
            PreviousHash = previousBlock.Hash,
            Timestamp = DateTime.UtcNow
        };

        if (!ValidateBlockTransactions(newBlock, Chain))
        {
            return (null, false);
        }

        newBlock.MerkleRoot = _hashingService.ComputeMerkleRoot(newBlock.Transactions);
        _miningService.MineBlock(newBlock, Difficulty);
        Chain.Add(newBlock);
        Mempool.RemoveTransactions(batchTransactions);

        if (newBlock.Index % _adjustmentInterval == 0)
        {
            AdjustDifficulty();
        }

        SaveToFile();
        return (newBlock, true);
    }

    public bool TryAddBlock(Block block)
    {
        if (block == null || block.Difficulty != Difficulty) return false;

        var candidate = new List<Block>(Chain) { block };
        if (!IsChainValid(candidate)) return false;

        Chain.Add(block);
        Mempool.RemoveTransactions(block.Transactions);

        if (block.Index % _adjustmentInterval == 0)
            AdjustDifficulty();

        SaveToFile();
        return true;
    }

    public void AddTransaction(Transaction transaction)
    {
        if (Chain.SelectMany(b => b.Transactions).Any(t => t.Id == transaction.Id)) 
        {
            throw new ArgumentException("Transaction already confirmed.");
        }
        if (transaction.IsCoinbase || transaction.From == "Coinbase")
        {
            throw new ArgumentException("Coinbase ERROR");
        }

        if (!_balanceService.HasSufficientBalance(transaction.From, transaction.Amount, Chain, Mempool.transactionsPending.ToList()))
        {
            Console.WriteLine($"Insufficient balance for transaction: {transaction.ToRawString()}");
            throw new ArgumentException($"Insufficient balance for transaction: {transaction.ToRawString()}");
        }
        var result = Mempool.AddTransactionToMempool(transaction);
        if (!result.isSuccess)
        {
            throw new ArgumentException(result.message);
        }
    }

    private void AdjustDifficulty()
    {
        var recent = Chain.Where(b => b.Index > 0).TakeLast(_adjustmentInterval).ToList();
        if (recent.Count == 0) return;

        var avgMiningTime = recent.Average(b => b.MiningDuration);

        if (avgMiningTime < _targetBlockTime)
        {
            Difficulty++;
            Console.WriteLine($"Difficulty increased to {Difficulty}");
        }
        else if (avgMiningTime > _targetBlockTime)
        {
            Difficulty = Math.Max(1, Difficulty - 1);
            Console.WriteLine($"Difficulty decreased to {Difficulty}");
        }
    }

    public bool TryReplaceChain(List<Block> newChain) 
    {
        if (newChain.Count <= Chain.Count) 
            return false;
        if (!IsChainValid(newChain)) 
            return false;
        if (newChain.Sum(c => c.Difficulty) < Chain.Sum(c => c.Difficulty))
            return false;
        var oldPending = Mempool.transactionsPending.ToList();
        Chain = new List<Block>(newChain);
        Difficulty = Chain.Last().Difficulty;
        Mempool.RemoveTransactions(Mempool.transactionsPending.ToList());
        foreach (var tx in oldPending) 
        {
            try
            {
                AddTransaction(tx);
            }
            catch (Exception) { }
        }
        SaveToFile();
        return true;
    }

    public bool IsChainValid(List<Block> chain)
    {
        for (int i = 1; i < chain.Count; i++)
        {
            var currentBlock = chain[i];
            var previousBlock = chain[i - 1];

            if (currentBlock.Index == 0) 
                continue;
            if (currentBlock.Hash != _hashingService.ComputeHashBlock(currentBlock)) 
                return false;
            if (currentBlock.PreviousHash != previousBlock.Hash)
                return false;
            if (!currentBlock.Hash.StartsWith(new string('0', currentBlock.Difficulty))) 
                return false;
            var computedMerkleRoot = _hashingService.ComputeMerkleRoot(currentBlock.Transactions);
            if (currentBlock.MerkleRoot != computedMerkleRoot)
                return false;

            if (i == 0)
                if (currentBlock.Transactions.Count != 0 || currentBlock.Difficulty != 1 )
                    return false;
            if (!ValidateBlockTransactions(currentBlock, chain.Take(i).ToList()))
                return false;
        }
        return true;
    }

    public bool ValidateBlockTransactions(Block block, List<Block> chainHistory)
    {
        if (block.Transactions == null || block.Transactions.Count > MaxTransactionsPerBlock || block.Transactions.Count == 0)
        {
            return false;
        }

        var rewardTransaction = block.Transactions.FirstOrDefault();
        if (rewardTransaction == null ||
            !rewardTransaction.IsCoinbase ||
            rewardTransaction.Amount != minerReward ||
            rewardTransaction.From != "Coinbase" ||
            string.IsNullOrWhiteSpace(rewardTransaction.To))
        {
            return false;
        }

        var ids = chainHistory.SelectMany(b => b.Transactions).Select(t => t.Id).ToHashSet();
        var accepted = new List<Transaction>();

        foreach (var tx in block.Transactions)
        {
            if (tx == rewardTransaction) continue;
            if (tx.IsCoinbase || ids.Contains(tx.Id)) return false;

            var validateResult = _transactionService.ValidateTransaction(tx);
            if (!validateResult.isValid) return false;
            if (!_balanceService.HasSufficientBalance(tx.From, tx.Amount, chainHistory, accepted)) return false;

            accepted.Add(tx);
        }
        return true;
    }
}
