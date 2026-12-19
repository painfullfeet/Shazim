using Shazim.Core.Models;

namespace Shazim.Core.Interfaces;

/// <summary>Sends an audio signature computed earlier (kept while the PC was offline).</summary>
public interface ISignatureRecognizer
{
    Task<RecognitionResult> IdentifySignatureAsync(string dataUri, int sampleMilliseconds, CancellationToken cancellationToken = default);
}
