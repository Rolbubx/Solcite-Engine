using System.Net;
using System.Net.Http.Headers;

namespace SolciteHub.Core;

/// <summary>
/// A file on a web server, read a part at a time (HTTP ranges): a zip's list of files without downloading the zip.
/// </summary>
internal sealed class RemoteFile(string url, long length, CancellationToken cancel) : Stream
{
    private const int Block = 64 * 1024;
    private byte[] _block = [];
    private long _blockStart;

    public override bool CanRead => true;
    public override bool CanSeek => true;
    public override bool CanWrite => false;
    public override long Length => length;
    public override long Position { get; set; }

    public override int Read(byte[] buffer, int offset, int count)
    {
        if (Position >= length || count == 0) return 0;
        if (Position < _blockStart || Position >= _blockStart + _block.Length) Fetch();
        int at = (int)(Position - _blockStart), read = Math.Min(count, _block.Length - at);
        Array.Copy(_block, at, buffer, offset, read);
        Position += read;
        return read;
    }

    private void Fetch()
    {
        // Whole blocks, and a full last one: that is where the zip's list is
        long start = Math.Max(0, Math.Min(Position, length - Block)), end = Math.Min(length, start + Block) - 1;
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Range = new RangeHeaderValue(start, end);
        using var response = Download.Http.Send(request, HttpCompletionOption.ResponseHeadersRead, cancel);
        // A server that ignores the range would send the whole file
        if (response.StatusCode != HttpStatusCode.PartialContent) throw new IOException("The server cannot send a part of the file.");
        var block = new byte[end - start + 1];
        using (var input = response.Content.ReadAsStream(cancel)) input.ReadExactly(block);
        (_block, _blockStart) = (block, start);
    }

    public override long Seek(long offset, SeekOrigin origin) => Position = origin switch
    {
        SeekOrigin.Begin => offset,
        SeekOrigin.Current => Position + offset,
        _ => length + offset,
    };

    public override void Flush() { }
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
