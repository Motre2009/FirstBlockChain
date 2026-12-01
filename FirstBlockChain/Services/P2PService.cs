using FirstBlockChain.Models;
using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Diagnostics;
using System.Linq;
using System.Linq.Expressions;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

namespace FirstBlockChain.Services;

public class P2PService
{
    private readonly BlockChain chain;
    private readonly TcpListener listener;
    private readonly int ownPort;
    private readonly List<(string ip, int port)> connectedPeers = new List<(string ip, int port)>();

    public P2PService(BlockChain chain, int port)
    {
        this.chain = chain;
        ownPort = port;
        listener = new TcpListener(System.Net.IPAddress.Any, port);
    }

    public async Task BroadcastBlock(Block block)
    {
        var message = new NetworkMessage() { Type = "BLOCK", Data = JsonSerializer.SerializeToElement(block) };
        var jsonMessage = JsonSerializer.Serialize(message);

        foreach (var peer in connectedPeers) 
        {
            try
            {
                using var tcpClient = new TcpClient();
                await tcpClient.ConnectAsync(peer.ip, peer.port);

                using var writer = new StreamWriter(tcpClient.GetStream());
                await writer.WriteLineAsync(jsonMessage);
                await writer.FlushAsync();
            }
            catch (Exception ex) 
            {
                Console.WriteLine($"Error occurred while broadcasting block to {peer.ip}:{peer.port}. Error: {ex.Message}");
            }
        }
    }

    public async Task BroadcastTransaction(Transaction transaction) 
    {
        var message = new NetworkMessage() { Type = "TRANSACTION", Data = JsonSerializer.SerializeToElement(transaction) };
        var jsonMessage = JsonSerializer.Serialize(message);

        foreach (var peer in connectedPeers)
        {
            try
            {
                using var tcpClient = new TcpClient();
                await tcpClient.ConnectAsync(peer.ip, peer.port);

                using var writer = new StreamWriter(tcpClient.GetStream());
                await writer.WriteLineAsync(jsonMessage);
                await writer.FlushAsync();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error occurred while broadcasting transaction to {peer.ip}:{peer.port}. Error: {ex.Message}");
            }
        }
    }

    public async Task ListenAsync() 
    {
        listener.Start();
        while (true) 
        {
            using var tcpClient = await listener.AcceptTcpClientAsync();
            try
            {
                using var reader = new StreamReader(tcpClient.GetStream());
                var jsonMessage = await reader.ReadLineAsync();
                if (jsonMessage == null) continue;
                 await ProcessMessage(JsonSerializer.Deserialize<NetworkMessage>(jsonMessage), tcpClient.GetStream());
            }
            catch (Exception ex) 
            {
                Console.WriteLine($"Error occurred while listening for messages. Error: {ex.Message}");
            }
        }
    }

    public async Task SyncAllAsync() 
    {
        await SyncPeersAsync();
        await SyncHelloAsync();
        await SyncChainAsync();
        await SyncMempoolAsync();
    }

    private async Task SyncChainAsync()
    {
        foreach (var peer in connectedPeers) 
        {
            try
            {
                using var tcpClient = new TcpClient();
                await tcpClient.ConnectAsync(peer.ip, peer.port);

                var requestMessage = new NetworkMessage() { Type = "GET_CHAIN", Data = JsonSerializer.SerializeToElement(0)};
                var jsonRequest = JsonSerializer.Serialize(requestMessage);
                var writer = new StreamWriter(tcpClient.GetStream()) { AutoFlush = true };
                await writer.WriteLineAsync(jsonRequest);
                await writer.FlushAsync();

                using var reader = new StreamReader(tcpClient.GetStream());
                var jsonResponse = await reader.ReadLineAsync();

                if (jsonResponse != null) 
                {
                    var responseMessage = JsonSerializer.Deserialize<NetworkMessage>(jsonResponse);
                    if (responseMessage.Type == "CHAIN") 
                    {
                        var recievedChain = responseMessage.Data.Value.Deserialize<List<Block>>();
                        lock (chain)
                        {
                            var isValid = chain.TryReplaceChain(recievedChain);
                            if (isValid)
                            {
                                Console.WriteLine($"Chain synchronized with peer {peer.ip}:{peer.port}");
                            }
                        }
                    }
                }
            }
            catch (Exception ex) 
            {
                Console.WriteLine($"Error occured while syncing chain with {peer.ip}:{peer.port}. Error {ex.Message}");
            }
        }
    }

    private async Task SyncPeersAsync() 
    {
        foreach (var peer in connectedPeers.ToList())
        {
            try
            {
                using var tcpClient = new TcpClient();
                await tcpClient.ConnectAsync(peer.ip, peer.port);

                var requestMessage = new NetworkMessage() { Type = "GET_PEERS", Data = JsonSerializer.SerializeToElement(0) };
                var jsonRequest = JsonSerializer.Serialize(requestMessage);
                var writer = new StreamWriter(tcpClient.GetStream()) { AutoFlush = true };
                await writer.WriteLineAsync(jsonRequest);
                await writer.FlushAsync();

                using var reader = new StreamReader(tcpClient.GetStream());
                var jsonResponse = await reader.ReadLineAsync();

                if (jsonResponse != null)
                {
                    var responseMessage = JsonSerializer.Deserialize<NetworkMessage>(jsonResponse);
                    if (responseMessage.Type == "PEERS")
                    {
                        var recievedPeers = responseMessage.Data.Value.Deserialize<List<string>>();
                        foreach (var address in recievedPeers)
                        {
                            var parts = address.Split(':');
                            AddPeer(parts[0], int.Parse(parts[1]));
                        }
                        Console.WriteLine($"Peers synchronized with peer {peer.ip}:{peer.port}");
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error occured while syncing peer with {peer.ip}:{peer.port}. Error {ex.Message}");
            }
        }
    }

    private async Task SyncHelloAsync() 
    {
        var message = new NetworkMessage() { Type = "HELLO", Data = JsonSerializer.SerializeToElement(ownPort) };
        var jsonMessage = JsonSerializer.Serialize(message);

        foreach (var peer in connectedPeers.ToList())
        {
            try
            {
                using var tcpClient = new TcpClient();
                await tcpClient.ConnectAsync(peer.ip, peer.port);

                using var writer = new StreamWriter(tcpClient.GetStream());
                await writer.WriteLineAsync(jsonMessage);
                await writer.FlushAsync();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error occurred while sending hello to {peer.ip}:{peer.port}. Error: {ex.Message}");
            }
        }
    }

    private async Task SyncMempoolAsync() 
    {
        foreach (var peer in connectedPeers)
        {
            try
            {
                using var tcpClient = new TcpClient();
                await tcpClient.ConnectAsync(peer.ip, peer.port);

                var requestMessage = new NetworkMessage() { Type = "GET_MEMPOOL", Data = JsonSerializer.SerializeToElement(0) };
                var jsonRequest = JsonSerializer.Serialize(requestMessage);
                var writer = new StreamWriter(tcpClient.GetStream()) { AutoFlush = true };
                await writer.WriteLineAsync(jsonRequest);
                await writer.FlushAsync();

                using var reader = new StreamReader(tcpClient.GetStream());
                var jsonResponse = await reader.ReadLineAsync();

                if (jsonResponse != null)
                {
                    var responseMessage = JsonSerializer.Deserialize<NetworkMessage>(jsonResponse);
                    if (responseMessage.Type == "MEMPOOL")
                    {
                        var recievedTransaction = responseMessage.Data.Value.Deserialize<List<Transaction>>();
                        lock (chain)
                        {
                            foreach (var tx in recievedTransaction)
                            {
                                try
                                {
                                    chain.AddTransaction(tx);
                                }
                                catch (Exception) { }
                            }
                            Console.WriteLine($"Mempool synchronized with peer {peer.ip}:{peer.port}");
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error occured while syncing mempool with {peer.ip}:{peer.port}. Error {ex.Message}");
            }
        }
    }

    private async Task ProcessMessage(NetworkMessage message, NetworkStream networkStream) 
    {
        switch (message.Type) 
        {
            case "BLOCK":
                var block = JsonSerializer.Deserialize<Block>(message.Data.Value);
                if (block != null && chain.TryAddBlock(block)) 
                {
                    Console.WriteLine($"New block added to the chain: {block.Index}");
                    await BroadcastBlock(block);
                }
                break;
            case "GET_CHAIN":
                {
                    NetworkMessage chainMssage;
                    lock (chain)
                    {
                        chainMssage = new NetworkMessage() { Type = "CHAIN", Data = JsonSerializer.SerializeToElement(chain.Chain) };
                    }

                    using var writer = new StreamWriter(networkStream);
                    await writer.WriteLineAsync(JsonSerializer.Serialize(chainMssage));
                    await writer.FlushAsync();
                }
                break;
            case "TRANSACTION":
                var tx = JsonSerializer.Deserialize<Transaction>(message.Data.Value);
                if (tx == null) break;
                try
                {
                    chain.AddTransaction(tx);
                    await BroadcastTransaction(tx);
                }
                catch (Exception ex) {}
                break;
            case "GET_MEMPOOL":
                {
                    NetworkMessage chainMssage;
                    lock (chain)
                    {
                        chainMssage = new NetworkMessage() { Type = "MEMPOOL", Data = JsonSerializer.SerializeToElement(chain.Mempool.transactionsPending.ToList()) };
                    }

                    using var writer = new StreamWriter(networkStream);
                    await writer.WriteLineAsync(JsonSerializer.Serialize(chainMssage));
                    await writer.FlushAsync();
                }
                break;
            case "GET_PEERS":
                {
                    NetworkMessage chainMssage;
                    lock (chain)
                    {
                        chainMssage = new NetworkMessage() { Type = "PEERS", Data = JsonSerializer.SerializeToElement(connectedPeers.Select(p => $"{p.ip}:{p.port}").ToList()) };
                    }

                    using var writer = new StreamWriter(networkStream);
                    await writer.WriteLineAsync(JsonSerializer.Serialize(chainMssage));
                    await writer.FlushAsync();
                }
                break;
            case "HELLO":
                var port = JsonSerializer.Deserialize<int>(message.Data.Value);
                AddPeer("127.0.0.1", port);
                break;
            default:
                Console.WriteLine($"Unknown message type: {message.Type}");
                break;
        }
    }

    public void AddPeer(string ip, int port) 
    {
        if (port == ownPort) return;
        if (!connectedPeers.Exists(p => p.ip == ip && p.port == port)) 
        {
            connectedPeers.Add((ip, port));
            Console.WriteLine($"New peer added: {ip}:{port}");
        }
    }
    public List<string> GetPeers()
    {
        return connectedPeers.Select(p => $"{p.ip}:{p.port}").ToList();
    }
}
