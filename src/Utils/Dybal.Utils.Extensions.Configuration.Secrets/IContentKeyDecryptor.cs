namespace Dybal.Utils.Extensions.Configuration.Secrets;

public interface IContentKeyDecryptor
{
    Task<byte[]> DecryptContentKeyAsync(SecretScope scope, byte[] encryptedKey, CancellationToken cancellationToken);
    byte[] DecryptContentKey(SecretScope scope, byte[] encryptedKey, CancellationToken cancellationToken);
}
