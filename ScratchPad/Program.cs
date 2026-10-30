using PowerAgentBox;
using System.Security.Cryptography;

var secretKey = RandomNumberGenerator.GetHexString(32); // Generates a 32-byte (256-bit) key in hex format

var encryptedText = Utils.Encrypt("Hello, World!", secretKey);
var decryptedText = Utils.Decrypt(encryptedText, secretKey);

Console.WriteLine(decryptedText);