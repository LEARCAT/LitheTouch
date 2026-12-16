// Win7 / .NET Framework 4.8 兼容层：授权链用到的 BCL / 密码学 API 补齐。
// 由 Directory.Build.targets 链接进每个 net48 工程；net8 工程不会编译本文件。

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;

namespace System
{
    /// <summary>.NET 6 DateOnly 的 net48 最小实现（授权码只需要日期与天数差）。</summary>
    internal readonly struct DateOnly : IEquatable<DateOnly>
    {
        private readonly DateTime _value;

        public DateOnly(int year, int month, int day) => _value = new DateTime(year, month, day);

        /// <summary>距 0001-01-01 的天数，语义与 .NET 6 DateOnly.DayNumber 一致。</summary>
        public int DayNumber => (int)(_value.Ticks / TimeSpan.TicksPerDay);

        public static DateOnly ParseExact(string value, string format, IFormatProvider provider)
            => new DateOnly(DateTime.ParseExact(value, format, provider, DateTimeStyles.None));

        public static DateOnly FromDayNumber(int dayNumber)
        {
            if (dayNumber < 0 || dayNumber > DateTime.MaxValue.Ticks / TimeSpan.TicksPerDay)
            {
                throw new ArgumentOutOfRangeException(nameof(dayNumber));
            }

            return new DateOnly(new DateTime((long)dayNumber * TimeSpan.TicksPerDay));
        }

        public override string ToString() => _value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        public string ToString(string format, IFormatProvider provider) => _value.ToString(format, provider);

        public bool Equals(DateOnly other) => _value.Equals(other._value);

        public override bool Equals(object? obj) => obj is DateOnly other && Equals(other);

        public override int GetHashCode() => _value.GetHashCode();

        private DateOnly(DateTime value) => _value = value;
    }
}

namespace System.Security.Cryptography
{
    /// <summary>.NET 5 DSASignatureFormat 的 net48 占位；仅支持项目实际使用的 P1363。</summary>
    internal enum DSASignatureFormat
    {
        IeeeP1363FixedFieldConcatenation = 1,
    }

    /// <summary>
    /// net48 的 ECDsaCng 直接产出/消费 P1363 定长签名，与 .NET 5+ 显式指定
    /// DSASignatureFormat 的结果一致。这里保留调用点写法，跨平台差异由兼容层吸收。
    /// </summary>
    internal static class ECDsaSignatureFormatCompat
    {
        public static byte[] SignData(this ECDsa ecdsa, byte[] data, HashAlgorithmName hashAlgorithm,
            DSASignatureFormat format)
        {
            EnsureP1363(format);
            return ecdsa.SignData(data, hashAlgorithm);
        }

        public static bool VerifyData(this ECDsa ecdsa, byte[] data, byte[] signature,
            HashAlgorithmName hashAlgorithm, DSASignatureFormat format)
        {
            EnsureP1363(format);
            return ecdsa.VerifyData(data, signature, hashAlgorithm);
        }

        private static void EnsureP1363(DSASignatureFormat format)
        {
            if (format != DSASignatureFormat.IeeeP1363FixedFieldConcatenation)
            {
                throw new NotSupportedException("net48 仅支持 P1363 定长 ECDSA 签名格式");
            }
        }
    }

    /// <summary>
    /// SubjectPublicKeyInfo (X.509 SPKI DER) 导入的 net48 实现。
    /// net48 的 RSA/ECDsa 没有 ImportSubjectPublicKeyInfo，手工解一层 ASN.1 后导入参数。
    /// </summary>
    internal static class SpkiImportCompat
    {
        public static void ImportSubjectPublicKeyInfo(this ECDsa ecdsa, byte[] spki, out int bytesRead)
        {
            var reader = new DerReader(spki);
            var top = reader.ReadSequence();
            var algorithm = top.ReadSequence();
            algorithm.ReadValue(0x06); // id-ecPublicKey (1.2.840.10045.2.1)
            var curveOid = FindOid(algorithm.ReadValue(0x06));
            var point = top.ReadBitString(out _);

            if (curveOid != "1.2.840.10045.3.1.7")
            {
                throw new CryptographicException($"不支持的椭圆曲线：{curveOid}");
            }

            if (point.Length != 65 || point[0] != 0x04)
            {
                throw new CryptographicException("ECDSA 公钥不是 P-256 未压缩点");
            }

            var parameters = new ECParameters
            {
                Curve = ECCurve.CreateFromValue("1.2.840.10045.3.1.7"),
                Q = new ECPoint
                {
                    X = point.Skip(1).Take(32).ToArray(),
                    Y = point.Skip(33).Take(32).ToArray(),
                },
            };
            ecdsa.ImportParameters(parameters);
            bytesRead = spki.Length;
        }

        public static void ImportSubjectPublicKeyInfo(this RSA rsa, byte[] spki, out int bytesRead)
        {
            var reader = new DerReader(spki);
            var top = reader.ReadSequence();
            top.ReadSequence(); // AlgorithmIdentifier：本实现只接受 RSA，OID 在 DER 中固定。
            var pkcs1 = new DerReader(top.ReadBitString(out _)).ReadSequence();
            var parameters = new RSAParameters
            {
                Modulus = ReadUnsignedInteger(pkcs1),
                Exponent = ReadUnsignedInteger(pkcs1),
            };
            rsa.ImportParameters(parameters);
            bytesRead = spki.Length;
        }

        private static string FindOid(byte[] encodedOid)
        {
            if (encodedOid.Length == 0)
            {
                return string.Empty;
            }

            // 本文件只需要识别 prime256v1；完整 OID 解码没有业务价值。
            var first = encodedOid[0];
            if (encodedOid.Length == 8 && encodedOid[1] == 0x86 && encodedOid[7] == 0x07)
            {
                return "1.2.840.10045.3.1.7";
            }

            return first == 0x2A ? "1.2.840.10045.2.1" : string.Empty;
        }

        private static byte[] ReadUnsignedInteger(DerReader reader)
        {
            var value = reader.ReadValue(0x02);
            var offset = 0;
            while (offset < value.Length - 1 && value[offset] == 0)
            {
                offset++;
            }

            return value.Skip(offset).ToArray();
        }

        /// <summary>只读取本项目密钥 DER 需要的 TLV 子集，不做通用 ASN.1 解析。</summary>
        internal sealed class DerReader
        {
            private readonly byte[] _data;
            private int _position;

            public DerReader(byte[] data) => _data = data;

            public DerReader ReadSequence() => new DerReader(ReadValue(0x30));

            public byte[] ReadValue(byte expectedTag)
            {
                if (_position >= _data.Length || _data[_position++] != expectedTag)
                {
                    throw new CryptographicException("公钥 DER 标签不符合预期");
                }

                var length = ReadLength();
                if (length < 0 || _position + length > _data.Length)
                {
                    throw new CryptographicException("公钥 DER 长度非法");
                }

                var value = new byte[length];
                Array.Copy(_data, _position, value, 0, length);
                _position += length;
                return value;
            }

            public byte[] ReadBitString(out int unusedBits)
            {
                var value = ReadValue(0x03);
                if (value.Length == 0)
                {
                    throw new CryptographicException("BIT STRING 为空");
                }

                unusedBits = value[0];
                return value.Skip(1).ToArray();
            }

            private int ReadLength()
            {
                var first = _data[_position++];
                if (first < 0x80)
                {
                    return first;
                }

                var count = first & 0x7F;
                if (count == 0 || count > 4 || _position + count > _data.Length)
                {
                    throw new CryptographicException("公钥 DER 长度非法");
                }

                var length = 0;
                for (var i = 0; i < count; i++)
                {
                    length = (length << 8) | _data[_position++];
                }

                return length;
            }
        }
    }

    /// <summary>.NET 5 ECDsa.ImportFromPem 的 net48 实现：只处理 PKCS#8 EC 私钥。</summary>
    internal static class PemKeyImportCompat
    {
        public static void ImportFromPem(this ECDsa ecdsa, string pem)
        {
            var body = string.Concat(pem.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries)
                .Where(line => !line.StartsWith("-----", StringComparison.Ordinal)));
            var der = Convert.FromBase64String(body);

            var pkcs8 = new SpkiImportCompat.DerReader(der).ReadSequence();
            pkcs8.ReadValue(0x02); // version
            pkcs8.ReadSequence();  // AlgorithmIdentifier
            var ecBytes = pkcs8.ReadValue(0x04);

            var ec = new SpkiImportCompat.DerReader(ecBytes).ReadSequence();
            ec.ReadValue(0x02); // ECPrivateKey version
            var d = ec.ReadValue(0x04);
            var publicKeyWrapper = ec.ReadValue(0xA1);
            var pointWithUnusedBits = new SpkiImportCompat.DerReader(publicKeyWrapper).ReadValue(0x03);
            var point = pointWithUnusedBits.Skip(1).ToArray();

            if (point.Length != 65 || point[0] != 0x04)
            {
                throw new CryptographicException("EC 私钥公钥点格式不正确");
            }

            ecdsa.ImportParameters(new ECParameters
            {
                Curve = ECCurve.CreateFromValue("1.2.840.10045.3.1.7"),
                D = d,
                Q = new ECPoint
                {
                    X = point.Skip(1).Take(32).ToArray(),
                    Y = point.Skip(33).Take(32).ToArray(),
                },
            });
        }
    }
}
