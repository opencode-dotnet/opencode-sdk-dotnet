using System.Buffers.Text;
using System.Text;
using OpenCode.Sdk.Machines.Internal.Link;

namespace OpenCode.Sdk.Machines;

/// <summary>
/// What a machine keeps after it has joined, to connect again without a join string. It is a secret: whoever has it can
/// connect as this machine.
/// </summary>
public sealed class MachinePairing
{
    private const string Prefix = "ocmachine_";
    private const byte Version = 1;
    private const int KeysSize = 1 + MachineIdentity.KeySize + MachineIdentity.KeySize;

    /// <summary>Reads a saved pairing.</summary>
    /// <param name="secret">The text that <see cref="Secret"/> gave.</param>
    /// <exception cref="ArgumentException">The text is not a pairing. The message does not repeat it.</exception>
    public MachinePairing(string secret)
    {
        ArgumentNullException.ThrowIfNull(secret);

        var bytes = Decode(secret);
        var addresses = bytes is [Version, ..] && bytes.Length > KeysSize ? ReadAddresses(bytes) : [];
        if (bytes is null || addresses.Count is 0)
        {
            throw new ArgumentException("The text is not a machine pairing.", nameof(secret));
        }

        Secret = secret;
        ServerKey = bytes.AsSpan(1, MachineIdentity.KeySize).ToArray();
        Identity = new MachineIdentity(bytes.AsSpan(1 + MachineIdentity.KeySize, MachineIdentity.KeySize).ToArray());
        Addresses = addresses;
    }

    internal MachinePairing(byte[] serverKey, MachineIdentity identity, IReadOnlyList<Uri> addresses)
    {
        ServerKey = serverKey;
        Identity = identity;
        Addresses = addresses;
        var reach = Encoding.UTF8.GetBytes(string.Join('\n', addresses.Select(static address => address.AbsoluteUri)));
        Secret = Prefix + Base64Url.EncodeToString([Version, .. serverKey, .. identity.Seed, .. reach]);
    }

    /// <summary>Gets the pairing as text, for a store that keeps secrets.</summary>
    public string Secret { get; }

    internal byte[] ServerKey { get; }

    internal MachineIdentity Identity { get; }

    internal IReadOnlyList<Uri> Addresses { get; }

    /// <summary>Prints the type's name only, never the secret.</summary>
    /// <returns>The name.</returns>
    public override string ToString() => nameof(MachinePairing);

    private static List<Uri> ReadAddresses(byte[] bytes) =>
        [.. Encoding.UTF8.GetString(bytes, KeysSize, bytes.Length - KeysSize).Split('\n')
            .Select(static address => Uri.TryCreate(address, UriKind.Absolute, out var uri) ? uri : null).OfType<Uri>()];

    private static byte[]? Decode(string secret)
    {
        try
        {
            return secret.StartsWith(Prefix, StringComparison.Ordinal) ? Base64Url.DecodeFromChars(secret.AsSpan(Prefix.Length)) : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }
}
