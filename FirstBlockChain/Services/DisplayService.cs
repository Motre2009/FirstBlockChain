using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using FirstBlockChain.Models;

namespace FirstBlockChain.Services;

public class DisplayService
{
    public void DisplayBlockChain(BlockChain blockChain)
    {
        foreach (var block in blockChain.GetChainSnapshot())
        {
            Console.WriteLine($"Index: {block.Index}");
            Console.WriteLine($"Author: {block.Author}");
            Console.WriteLine($"Timestamp: {block.Timestamp}");
            Console.WriteLine($"Hash: {block.Hash}");
            Console.WriteLine($"Previous Hash: {block.PreviousHash}");
            Console.WriteLine($"Merkle Root: {block.MerkleRoot}");
            Console.WriteLine($"Nonce: {block.Nonce}");
            foreach (var transaction in block.Transactions)
            {
                Console.WriteLine($"{transaction.ToRawString()}");
            }
            Console.WriteLine(new string('-', 50));
        }
    }

    public void DisplayMempool(Mempool mempool)
    {
        DisplayMempool(mempool.transactionsPending);
    }

    public void DisplayMempool(IReadOnlyList<Transaction> transactions)
    {
        Console.WriteLine("Pending Transactions in Mempool:");
        foreach (var transaction in transactions)
        {
            Console.WriteLine($"{transaction.ToRawString()}");
        }
        Console.WriteLine(new string('-', 50));
    }
}
