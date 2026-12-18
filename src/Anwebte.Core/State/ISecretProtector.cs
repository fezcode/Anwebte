namespace Anwebte.Core.State;

/// <summary>Encrypts vault bytes at rest.</summary>
public interface ISecretProtector
{
    byte[] Protect(byte[] plain);
    byte[] Unprotect(byte[] cipher);
}
