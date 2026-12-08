namespace VlanManager.Core.Services;

/// <summary>A networking operation failed for a reason worth showing to the user as is.</summary>
public sealed class NetworkOperationException(string message, Exception? inner = null) : Exception(message, inner)
{
    internal static void ThrowIf(string? error)
    {
        if (error is not null) throw new NetworkOperationException(error);
    }
}
