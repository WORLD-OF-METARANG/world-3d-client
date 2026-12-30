using System;
using System.Security.Cryptography;
using System.Text;
using UnityEngine;

namespace Network_A.Avatar
{
    //* ارائه دهنده پیش‌فرض توکن Meta 3D بر پایه PlayerPrefs (رمزنگاری ساده، مشابه SecureTokenStorage).
    //* توکن تولیدی محیط توسعه نیست؛ مقدار real پس از ورود از طریق SetToken یا پیاده‌سازی جایگزین IMeta3dAvatarTokenProviderตั้ง می شود.
    [DisallowMultipleComponent]
    public class Meta3dAvatarTokenProvider : MonoBehaviour, IMeta3dAvatarTokenProvider
    {
        public static Meta3dAvatarTokenProvider Instance { get; private set; }

        const string TokenKey = "Meta3d_AccessToken_V1";
        const string KeySeed = "MetaverseRang_Meta3d_Token_2026";

        [Header("Meta 3D Token")]
        [SerializeField, Tooltip("توکن سیستمی سه بعدی متا (قطعه کد توسعه؛ مقدار real از ورود مقداردهی شود).")]
        private string meta3dAccessToken = string.Empty;

        [SerializeField, Tooltip("در صورت به‌روزرسانی توکن از سمت سرور، این مقدار به صورت خودکار تنظیم می‌شود.")]
        private bool autoPersist = true;

        public event Action OnTokenInvalidated;

        bool hasLoaded;

        void Awake()
        {
            if (Instance == null)
            {
                Instance = this;
                DontDestroyOnLoad(gameObject);
                LoadToken();
                hasLoaded = true;
            }
            else
            {
                Destroy(gameObject);
            }
        }

        //* تلاش برای خواندن توکن فعلی.
        public bool TryGetToken(out string token)
        {
            if (!hasLoaded) LoadToken();
            token = string.IsNullOrEmpty(meta3dAccessToken) ? null : meta3dAccessToken;
            return !string.IsNullOrEmpty(token);
        }

        //* ذخیره توکن (کد ورود/فراخوانی real این را صدا می zincد).
        public void SetToken(string token)
        {
            var previous = meta3dAccessToken;
            meta3dAccessToken = string.IsNullOrEmpty(token) ? string.Empty : token.Trim();
            if (autoPersist && !string.Equals(previous, meta3dAccessToken))
            {
                SaveToken();
            }
            if (!string.IsNullOrEmpty(meta3dAccessToken)) Debug.Log("[Meta3dAvatarTokenProvider] Token stored (len=" + meta3dAccessToken.Length + ").");
        }

        //* پاک کردن توکن.
        public void ClearToken()
        {
            if (string.IsNullOrEmpty(meta3dAccessToken)) return;
            meta3dAccessToken = string.Empty;
            if (autoPersist)
            {
                if (PlayerPrefs.HasKey(TokenKey)) PlayerPrefs.DeleteKey(TokenKey);
                PlayerPrefs.Save();
            }
            Debug.Log("[Meta3dAvatarTokenProvider] Token cleared.");
        }

        //* این توکن را از PlayerPrefs بار می‌کند (رمزگشای ساده).
        void LoadToken()
        {
            if (!PlayerPrefs.HasKey(TokenKey))
            {
                meta3dAccessToken = string.Empty;
                return;
            }
            try
            {
                meta3dAccessToken = Decrypt(PlayerPrefs.GetString(TokenKey));
            }
            catch
            {
                meta3dAccessToken = string.Empty;
            }
        }

        void SaveToken()
        {
            if (string.IsNullOrEmpty(meta3dAccessToken))
            {
                if (PlayerPrefs.HasKey(TokenKey)) PlayerPrefs.DeleteKey(TokenKey);
            }
            else
            {
                PlayerPrefs.SetString(TokenKey, Encrypt(meta3dAccessToken));
            }
            PlayerPrefs.Save();
        }

        static string Encrypt(string plainText)
        {
            byte[] key = BuildKey();
            byte[] iv = new byte[16];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(iv);
            using (var aes = Aes.Create())
            {
                aes.Key = key;
                aes.IV = iv;
                aes.Mode = CipherMode.CBC;
                aes.Padding = PaddingMode.PKCS7;
                using (var enc = aes.CreateEncryptor())
                {
                    byte[] plain = Encoding.UTF8.GetBytes(plainText);
                    byte[] cipher = enc.TransformFinalBlock(plain, 0, plain.Length);
                    byte[] output = new byte[iv.Length + cipher.Length];
                    Buffer.BlockCopy(iv, 0, output, 0, iv.Length);
                    Buffer.BlockCopy(cipher, 0, output, iv.Length, cipher.Length);
                    return Convert.ToBase64String(output);
                }
            }
        }

        static string Decrypt(string cipherText)
        {
            try
            {
                byte[] all = Convert.FromBase64String(cipherText);
                if (all.Length <= 16) return null;
                byte[] iv = new byte[16];
                byte[] cipher = new byte[all.Length - 16];
                Buffer.BlockCopy(all, 0, iv, 0, 16);
                Buffer.BlockCopy(all, 16, cipher, 0, cipher.Length);
                using (var aes = Aes.Create())
                {
                    aes.Key = BuildKey();
                    aes.IV = iv;
                    aes.Mode = CipherMode.CBC;
                    aes.Padding = PaddingMode.PKCS7;
                    using (var dec = aes.CreateDecryptor())
                    {
                        byte[] plain = dec.TransformFinalBlock(cipher, 0, cipher.Length);
                        return Encoding.UTF8.GetString(plain);
                    }
                }
            }
            catch
            {
                return null;
            }
        }

        static byte[] BuildKey()
        {
            byte[] seedBytes = Encoding.UTF8.GetBytes(KeySeed);
            using (var sha = SHA256.Create()) return sha.ComputeHash(seedBytes);
        }
    }
}
