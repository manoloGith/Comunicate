package dev.mobilebridge.core

import java.io.ByteArrayInputStream
import java.io.ByteArrayOutputStream
import java.io.EOFException
import kotlinx.serialization.json.JsonPrimitive
import kotlinx.serialization.json.buildJsonObject
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertFailsWith
import kotlin.test.assertNull

class FramingTest {
    private fun frame(s: String) = ByteArrayOutputStream().also { FrameWriter(it).write(s.toByteArray()) }.toByteArray()
    private fun read(s: String) = FrameReader(ByteArrayInputStream(frame(s))).readMessage()

    @Test fun roundTrip() {
        val m = Message(type = "ping", id = 7, body = buildJsonObject { put("ts", JsonPrimitive(123)) })
        val out = ByteArrayOutputStream(); FrameWriter(out).writeMessage(m)
        assertEquals(m, FrameReader(ByteArrayInputStream(out.toByteArray())).readMessage())
    }
    @Test fun canonicalEncoding() =
        assertEquals("""{"v":1,"type":"ping","id":1,"body":{"ts":5}}""", Message(type = "ping", id = 1, body = buildJsonObject { put("ts", JsonPrimitive(5)) }).encode().decodeToString())
    @Test fun cleanEof() = assertNull(FrameReader(ByteArrayInputStream(ByteArray(0))).read())
    @Test fun truncatedHeader() { assertFailsWith<EOFException> { FrameReader(ByteArrayInputStream(byteArrayOf(0, 0))).read() } }
    @Test fun oversized() = assertEquals(ErrorCode.BAD_FRAME, assertFailsWith<ProtocolException> { FrameReader(ByteArrayInputStream(byteArrayOf(0, 1, 0, 1))).read() }.code)
    @Test fun zeroLength() = assertEquals(ErrorCode.BAD_FRAME, assertFailsWith<ProtocolException> { FrameReader(ByteArrayInputStream(byteArrayOf(0, 0, 0, 0))).read() }.code)
    @Test fun garbage() = assertEquals(ErrorCode.BAD_MESSAGE, assertFailsWith<ProtocolException> { read("nope") }.code)
    @Test fun wrongVersion() = assertEquals(ErrorCode.UNSUPPORTED_VERSION, assertFailsWith<ProtocolException> { read("""{"v":0,"type":"ping","id":1}""") }.code)
    @Test fun badType() = assertEquals(ErrorCode.BAD_MESSAGE, assertFailsWith<ProtocolException> { read("""{"v":1,"type":"Ping!","id":1}""") }.code)
    @Test fun unknownFieldsIgnored() = assertEquals(3L, read("""{"v":1,"type":"ping","id":3,"x":1}""")!!.id)

    @Test fun protocolExamplesParse() {
        val dir = generateSequence(java.io.File("").absoluteFile) { it.parentFile }.map { java.io.File(it, "protocol/examples") }.first { it.isDirectory }
        dir.listFiles { f -> f.name.endsWith(".json") && !f.name.startsWith("discovery") }!!.forEach { Message.decode(it.readBytes()).validate() }
    }

    @Test fun sasIsDeterministicAndSixDigits() {
        val fpA = "aa".repeat(32); val fpB = "bb".repeat(32); val n1 = ByteArray(32) { 1 }; val n2 = ByteArray(32) { 2 }
        val c = Sas.code(fpA, fpB, n1, n2)
        assertEquals(6, c.length); assertEquals(c, Sas.code(fpA, fpB, n1, n2))
        kotlin.test.assertNotEquals(c, Sas.code(fpB, fpA, n1, n2))
        assertEquals("666549", c) // vector compartido con .NET (SasCrossLanguageVector)
    }

    @Test fun pathSafety() {
        val s = dev.mobilebridge.core.features.PathSafety::sanitize
        assertEquals("a/b.txt", s("a/b.txt"))
        listOf("../x", "/etc/passwd", "a//b", "C:\\x", "a/./b", "a\\b", "con:x", "a/b.", "").forEach { assertNull(s(it), it) }
    }
}
