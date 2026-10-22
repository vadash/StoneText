namespace StoneText.App.BookProcessing;

/// <summary>
/// A user-visible import failure naming the reason (corrupt archive, missing spine, unsafe path,
/// collision). It never represents a completed import.
/// </summary>
public sealed class ImportFailedException(string message) : Exception(message);
