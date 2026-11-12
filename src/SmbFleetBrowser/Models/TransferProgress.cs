namespace SmbFleetBrowser.Models;

/// <summary>Bytes copied so far for the file or folder that is currently transferring.</summary>
public readonly record struct TransferProgress(string Name, long BytesTransferred, long TotalBytes)
{
    public double Percent
    {
        get
        {
            if (TotalBytes <= 0)
            {
                return 100;
            }

            var percent = BytesTransferred * 100d / TotalBytes;
            if (percent < 0)
            {
                return 0;
            }

            return percent > 100 ? 100 : percent;
        }
    }
}
