class Pcm16CaptureProcessor extends AudioWorkletProcessor {
  constructor() {
    super()
    this.frameSize = 1200
    this.frame = new Int16Array(this.frameSize)
    this.offset = 0
  }

  process(inputs) {
    const channel = inputs[0]?.[0]
    if (!channel) return true

    for (let index = 0; index < channel.length; index += 1) {
      const sample = Math.max(-1, Math.min(1, channel[index]))
      this.frame[this.offset] = sample < 0
        ? Math.round(sample * 32768)
        : Math.round(sample * 32767)
      this.offset += 1

      if (this.offset === this.frameSize) {
        const frame = this.frame
        this.frame = new Int16Array(this.frameSize)
        this.offset = 0
        this.port.postMessage(frame.buffer, [frame.buffer])
      }
    }

    return true
  }
}

registerProcessor('pcm16-capture', Pcm16CaptureProcessor)
