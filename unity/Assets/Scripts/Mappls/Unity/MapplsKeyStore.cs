// Reads the publishable key that the editor installer copied into a git-ignored Resources asset.
// The runtime never reads .env and never accepts a secret (msk_) key.
using UnityEngine;

namespace ArMap.Mappls
{
    public static class MapplsKeyStore
    {
        /// <summary>Resources name of the key asset (Assets/Resources/MapplsKey.txt).</summary>
        public const string ResourceName = "MapplsKey";
        /// <summary>Project-relative path the editor installer writes. Git-ignored.</summary>
        public const string AssetPath = "Assets/Resources/MapplsKey.txt";

        /// <summary>Main thread only. Throws MapplsException (never containing the key) when the asset
        /// is missing or does not hold an mpk_ key.</summary>
        public static string LoadPublishableKey()
        {
            TextAsset asset = Resources.Load<TextAsset>(ResourceName);
            if (asset == null)
                throw new MapplsException("The Mappls map key is missing from this build. In the Unity Editor run AR Map > Install Mappls Key, then rebuild.");
            return MapplsKeyRules.RequirePublishable(asset.text);
        }
    }
}
