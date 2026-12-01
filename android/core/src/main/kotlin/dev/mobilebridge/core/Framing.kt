package dev.mobilebridge.core

import java.io.DataInputStream
import java.io.DataOutputStream
import java.io.EOFException
import java.io.InputStream
import java.io.OutputStream

/** Tramas: uint32 big-endian con la longitud + carga JSON UTF-8 (≤ 64 KiB). */
class FrameReader(input: InputStream, private val maxBytes: Int = Protocol.MAX_FRAME_BYTES) {
    private val din = DataInputStream(input)

    fun read(): ByteArray? {
        val b0 = din.read()
        if (b0 < 0) return null
        val b1 = din.read(); val b2 = din.read(); val b3 = din.read()
        if (b1 < 0 || b2 < 0 || b3 < 0) throw EOFException("truncated frame header")
        val len = (b0.toLong() shl 24) or (b1.toLong() shl 16) or (b2.toLong() shl 8) or b3.toLong()
        if (len <= 0 || len > maxBytes) throw ProtocolException(ErrorCode.BAD_FRAME, "invalid frame length $len")
        val buf = ByteArray(len.toInt())
        din.readFully(buf)
        return buf
    }

    fun readMessage(): Message? {
        val payload = read() ?: return null
        val msg = Message.decode(payload)
        if (msg.v != Protocol.VERSION) throw ProtocolException(ErrorCode.UNSUPPORTED_VERSION, "v=${msg.v}")
        msg.validate()
        return msg
    }
}

class FrameWriter(output: OutputStream, private val maxBytes: Int = Protocol.MAX_FRAME_BYTES) {
    private val dout = DataOutputStream(output)

    @Synchronized
    fun write(payload: ByteArray) {
        if (payload.isEmpty() || payload.size > maxBytes) throw ProtocolException(ErrorCode.BAD_FRAME, "frame size ${payload.size} out of range")
        dout.writeInt(payload.size)
        dout.write(payload)
        dout.flush()
    }

    fun writeMessage(msg: Message) = write(msg.encode())
}
