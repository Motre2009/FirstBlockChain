using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace FirstBlockChain.Models;

public class Block
{
    public int Index { get; set; }
    public string Author { get; set; } = "";
    public DateTime Timestamp { get; set; }
    public List<Transaction> Transactions { get; set; }
    public string Data { get; set; } = "";
    public string Hash { get; set; }
    public int DifficultyAtMining { get; set; }
    public string PreviousHash { get; set; }
    public int Nonce { get; set; }
    public string MerkleRoot { get; set; }
    public double MiningDuration { get; set; }
    public long Attempts { get; set; }
    }

