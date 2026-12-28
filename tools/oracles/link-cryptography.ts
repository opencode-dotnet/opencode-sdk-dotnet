// Random cases for the cryptography of the machine link, computed by Bun's own implementation (BoringSSL).
//
// It writes X25519, Ed25519 and AES-256-GCM cases to random-cases.json in
// tests/OpenCode.Sdk.Machines.Tests/Cryptography/Fixtures, which the tests compare with our code on every target.
// The cases come from a seed, so the same call writes the same file:
//
//   bun tools/oracles/link-cryptography.ts
//
// When a file under Internal/Cryptography changes, run the tests once against many fresh cases, and then bring the
// stored file back:
//
//   bun tools/oracles/link-cryptography.ts 100000 "$(date)"
import { createCipheriv, createHash, createPrivateKey, createPublicKey, diffieHellman, sign } from "node:crypto"
import { writeFileSync } from "node:fs"
import { dirname, join } from "node:path"
import { fileURLToPath } from "node:url"

const count = Number(process.argv[2] ?? 200)
const seed = process.argv[3] ?? "opencode-sdk-dotnet"
const target = join(
  dirname(fileURLToPath(import.meta.url)), "..", "..",
  "tests", "OpenCode.Sdk.Machines.Tests", "Cryptography", "Fixtures", "random-cases.json",
)

let drawn = 0
function random(length: number): Buffer {
  const blocks: Buffer[] = []
  for (let size = 0; size < length; size += 64) {
    blocks.push(createHash("sha512").update(`${seed}/${drawn++}`).digest())
  }
  return Buffer.concat(blocks).subarray(0, length)
}

// The fixed bytes in front of a raw key (RFC 8410).
const x25519Private = Buffer.from("302e020100300506032b656e04220420", "hex")
const x25519Public = Buffer.from("302a300506032b656e032100", "hex")
const ed25519Private = Buffer.from("302e020100300506032b657004220420", "hex")
const privateKey = (prefix: Buffer, key: Buffer) =>
  createPrivateKey({ key: Buffer.concat([prefix, key]), format: "der", type: "pkcs8" })

const cases = Array.from({ length: count }, (_, index) => index)
const x25519 = cases.map(() => {
  const own = random(32)
  const peer = random(32)
  const peerKey = createPublicKey({ key: Buffer.concat([x25519Public, peer]), format: "der", type: "spki" })
  const secret = diffieHellman({ privateKey: privateKey(x25519Private, own), publicKey: peerKey })
  return { privateKey: own.toString("hex"), publicKey: peer.toString("hex"), secret: secret.toString("hex") }
})

const ed25519 = cases.map((index) => {
  const ownSeed = random(32)
  const message = random(index % 150)
  const key = privateKey(ed25519Private, ownSeed)
  const publicKey = createPublicKey(key).export({ format: "der", type: "spki" }).subarray(-32)
  return {
    seed: ownSeed.toString("hex"),
    publicKey: publicKey.toString("hex"),
    message: message.toString("hex"),
    signature: sign(null, message, key).toString("hex"),
  }
})

const aesGcm = cases.map((index) => {
  const key = random(32)
  const nonce = random(12)
  const associatedData = random(index % 40)
  // Every hundredth text needs more than one round of the 4,096 bytes of key stream that our code makes at once.
  const plaintext = random(index % 100 === 99 ? 9_000 + (index % 16) : (index * 7) % 150)
  const cipher = createCipheriv("aes-256-gcm", key, nonce)
  cipher.setAAD(associatedData)
  const sealed = Buffer.concat([cipher.update(plaintext), cipher.final(), cipher.getAuthTag()])
  return {
    key: key.toString("hex"),
    nonce: nonce.toString("hex"),
    associatedData: associatedData.toString("hex"),
    plaintext: plaintext.toString("hex"),
    sealed: sealed.toString("hex"),
  }
})

writeFileSync(target, JSON.stringify({ x25519, ed25519, aesGcm }, null, 1) + "\n")
console.log(`${count} cases of each from "${seed}"`)
