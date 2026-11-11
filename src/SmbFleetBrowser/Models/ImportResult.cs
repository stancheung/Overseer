namespace SmbFleetBrowser.Models;

/// <summary>Outcome of a CSV import: how many hosts were added and how many existing rows were refreshed.</summary>
public readonly record struct ImportResult(int Inserted, int Updated)
{
    public int Total => Inserted + Updated;
}
