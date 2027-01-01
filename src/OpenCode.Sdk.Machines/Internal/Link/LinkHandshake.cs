using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using OpenCode.Sdk.Machines.Internal.Cryptography;

namespace OpenCode.Sdk.Machines.Internal.Link;

/// <summary>
/// The machine's side of opencode's link handshake (upstream <c>core/src/machine/link.ts</c>, <c>dial</c>). The server
/// proves its key first. Only then does the machine show its own key and the join secret, so no other server can
/// receive the secret. Every message has one fixed length, and every refusal reads the same. Each step works once
/// and in order, because a second session with the same keys would encrypt two messages under one counter.
/// </summary>
internal sealed class LinkHandshake : IDisposable
{
    private const int SecondMessageSize = LinkKeyPair.KeySize + LinkKeyPair.KeySize + AesGcmKey.TagSize
        + MachineIdentity.KeySize + MachineIdentity.SignatureSize + AesGcmKey.TagSize;

    private static readonly byte[] Prologue = Encoding.ASCII.GetBytes("opencode-link-v1");
    private static readonly byte[] ServerDomain = Encoding.ASCII.GetBytes("opencode-link-v1/home:");
    private static readonly byte[] MachineDomain = Encoding.ASCII.GetBytes("opencode-link-v1/machine:");

    private readonly byte[] _serverKey;
    private readonly MachineIdentity _identity;
    private readonly byte[]? _secret;
    private readonly NoiseInitiator _noise;
    private Step _next = Step.Start;

    /// <summary>Initializes a handshake with keys made for this connection.</summary>
    /// <param name="serverKey">The key the server has to prove.</param>
    /// <param name="identity">The machine's own key.</param>
    /// <param name="secret">The join string's secret on first contact; <see langword="null"/> once paired.</param>
    public LinkHandshake(byte[] serverKey, MachineIdentity identity, byte[]? secret)
        : this(serverKey, identity, secret, LinkRandom.GetBytes(LinkKeyPair.KeySize), LinkRandom.GetBytes(LinkKeyPair.KeySize))
    {
    }

    /// <summary>Initializes a handshake with given connection keys, to repeat a recorded one.</summary>
    internal LinkHandshake(byte[] serverKey, MachineIdentity identity, byte[]? secret, byte[] staticKey, byte[] ephemeralKey)
    {
        Debug.Assert(serverKey.Length is MachineIdentity.KeySize, "The join string and the pairing refuse a key of another length.");
        Debug.Assert(secret is null or { Length: LinkKeyPair.KeySize }, "The join string refuses a secret of another length.");

        _serverKey = serverKey;
        _identity = identity;
        _secret = secret is null ? null : [.. secret];
        _noise = new NoiseInitiator(Prologue, staticKey, ephemeralKey);
    }

    /// <summary>Writes the first message.</summary>
    public byte[] Start()
    {
        Enter(Step.Start);
        var first = _noise.WriteFirst();
        _next = Step.Answer;
        return first;
    }

    /// <summary>Checks the server's proof and writes the machine's own.</summary>
    /// <exception cref="OpenCodeTransportException">The answer does not prove the expected server.</exception>
    public byte[] Answer(ArraySegment<byte> message)
    {
        Enter(Step.Answer);
        if (message.Count is not SecondMessageSize)
        {
            throw LinkRefusal.Create();
        }

        var firstHash = _noise.Hash;
        try
        {
            var proof = _noise.ReadSecond(message).AsSpan();
            if (!proof[..MachineIdentity.KeySize].SequenceEqual(_serverKey)
                || !MachineIdentity.Verify(_serverKey, [.. ServerDomain, .. _noise.RemoteStatic, .. firstHash],
                    proof[MachineIdentity.KeySize..].ToArray()))
            {
                throw LinkRefusal.Create();
            }

            // Without a secret the message carries zeros, so its length does not tell a first contact from a later one.
            var signature = _identity.Sign([.. MachineDomain, .. _noise.LocalStatic, .. _noise.Hash]);
            byte[] payload = [.. _identity.PublicKey, .. signature, (byte)(_secret is null ? 0 : 1), .. _secret ?? new byte[LinkKeyPair.KeySize]];
            var third = _noise.WriteThird(payload);
            Secret.Wipe(payload);
            _next = Step.Complete;
            return third;
        }
        catch (CryptographicException exception)
        {
            throw LinkRefusal.Create(exception);
        }
    }

    /// <summary>Reads the server's welcome and hands over the finished link.</summary>
    /// <exception cref="OpenCodeTransportException">The welcome is not a valid one.</exception>
    public LinkSession Complete(ArraySegment<byte> welcome)
    {
        Enter(Step.Complete);
        LinkSession? session = null;
        try
        {
            session = new LinkSession(_noise.Split());
            session.ReadWelcome(welcome);
            var completed = session;
            session = null;
            return completed;
        }
        finally
        {
            session?.Dispose();
        }
    }

    public void Dispose()
    {
        _next = Step.None;
        _noise.Dispose();
        Secret.Wipe(_secret);
    }

    /// <summary>Takes the step, and leaves none to take: only a step that succeeds names the next one.</summary>
    private void Enter(Step step)
    {
        if (_next != step)
        {
            throw new InvalidOperationException("A link handshake runs once, step by step.");
        }

        _next = Step.None;
    }

    private enum Step
    {
        None,
        Start,
        Answer,
        Complete,
    }
}
