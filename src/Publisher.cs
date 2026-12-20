using System;
using System.Security.Cryptography;

namespace Hajimi
{
    // RSA-3072 public key. The detached signature covers the complete ZIP,
    // including its project and version manifest, with RSA-PSS and SHA-256.
    internal static class Publisher
    {
        internal const int SignatureBytes = 384;
        private const string Modulus = "zV6Axg668C8XuzLY9qxYwZ8DX8DuL87kazVHhsrX+O644ZUGTAPumYHAdeOUsK23RdqHegkay/TLlPbn3PRlMTa41MZNZHtklwv7epGXk5jVTO7XITbWwjWSmPRlz5W1HXjsNEzx0WdMrPoArxGFB3Ea5zL0+IvpZwPExSGM510U9hYOEwhqf7jjJPWT0I0MbVYJOS+OYx3XEg3nhFaPrE2hu+6n6qAg08oGDVYN5+DG/839ZiSQYeld79yF49AAEgkcPbd9PRaDhkOJxbm9xUy64+/N07SvSwa/GkpaprCRfv6EAD1jvJgoGZFJoUvO6v6GIMvrD/2m28U6J8+v76kEI9KwZOWB2caCLnRsqBJdBj2yX9q0iXTLLohAWpC+IjET7S8xlfi8VkjxA4iTlHEeKb39kDNlh+pP9OMVOhPnE5HvM3IaDXUM6c4r3QeQGgrNTS5UPRLD1EKYFfRLyTiWafDb8mWIa/2TQr5SRyT75V7fQn1YhSM9nIYfmLUF";

        internal static bool Verify(byte[] hash, byte[] signature)
        {
            if (hash == null || hash.Length != 32 || signature == null || signature.Length != SignatureBytes)
                return false;
            using (var rsa = new RSACng())
            {
                rsa.ImportParameters(new RSAParameters {
                    Modulus = Convert.FromBase64String(Modulus), Exponent = new byte[] { 1, 0, 1 }
                });
                return rsa.VerifyHash(hash, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pss);
            }
        }
    }
}
