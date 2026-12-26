using System.Security.Cryptography;

namespace Dybal.Utils.Extensions.Configuration.Secrets;

public interface ISecretKeyResolver
{
    Task<RSA> GetPublicKeyAsync(SecretScope scope, CancellationToken cancellationToken);
    Task<RSA> GetDecryptionKeyAsync(SecretScope scope, CancellationToken cancellationToken);
}
