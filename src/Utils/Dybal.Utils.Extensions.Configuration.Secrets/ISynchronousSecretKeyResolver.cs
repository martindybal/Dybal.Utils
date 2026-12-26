using System.Security.Cryptography;

namespace Dybal.Utils.Extensions.Configuration.Secrets;

public interface ISynchronousSecretKeyResolver : ISecretKeyResolver
{
    RSA GetDecryptionKey(SecretScope scope, CancellationToken cancellationToken);
}
