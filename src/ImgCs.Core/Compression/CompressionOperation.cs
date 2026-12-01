namespace ImgCs.Core.Compression;

internal enum OperationStatus : byte
{
    Done,
    NeedMoreInput,
    DestinationTooSmall,
    InvalidData,
}

internal readonly struct CompressionOperation
{
    public readonly int BytesConsumed;
    public readonly int BytesWritten;
    public readonly OperationStatus Status;

    public CompressionOperation(int bytesConsumed, int bytesWritten, OperationStatus status)
    {
        BytesConsumed = bytesConsumed;
        BytesWritten = bytesWritten;
        Status = status;
    }
}
