import { useCallback, useEffect, useRef, useState } from 'react'
import './App.css'

type ConnectionState = 'idle' | 'connecting' | 'connected' | 'listening' | 'thinking' | 'speaking'

type TranscriptEntry = {
  id: number
  role: 'user' | 'assistant'
  text: string
}

type ServerMessage = {
  type: 'status' | 'transcript' | 'error'
  state?: ConnectionState
  role?: 'user' | 'assistant'
  text?: string
  isFinal?: boolean
  message?: string
}

const stateLabels: Record<ConnectionState, string> = {
  idle: 'Ready to connect',
  connecting: 'Connecting to the voice service',
  connected: 'Connected',
  listening: 'Listening',
  thinking: 'Thinking',
  speaking: 'Assistant speaking',
}

function App() {
  const [connectionState, setConnectionState] = useState<ConnectionState>('idle')
  const [transcript, setTranscript] = useState<TranscriptEntry[]>([])
  const [error, setError] = useState('')
  const socketRef = useRef<WebSocket | null>(null)
  const streamRef = useRef<MediaStream | null>(null)
  const audioContextRef = useRef<AudioContext | null>(null)
  const sourceRef = useRef<MediaStreamAudioSourceNode | null>(null)
  const captureNodeRef = useRef<AudioWorkletNode | null>(null)
  const playbackTimeRef = useRef(0)
  const nextTranscriptId = useRef(0)
  const startupCancelledRef = useRef(false)
  const startPendingRef = useRef(false)

  const releaseAudio = useCallback(() => {
    captureNodeRef.current?.disconnect()
    sourceRef.current?.disconnect()
    captureNodeRef.current = null
    sourceRef.current = null

    streamRef.current?.getTracks().forEach((track) => track.stop())
    streamRef.current = null

    const audioContext = audioContextRef.current
    audioContextRef.current = null
    if (audioContext && audioContext.state !== 'closed') {
      void audioContext.close()
    }
  }, [])

  const endConversation = useCallback(() => {
    startupCancelledRef.current = true
    const socket = socketRef.current
    socketRef.current = null
    if (socket && socket.readyState < WebSocket.CLOSING) {
      socket.close(1000, 'Conversation ended')
    }
    releaseAudio()
    setConnectionState('idle')
  }, [releaseAudio])

  useEffect(() => () => {
    startupCancelledRef.current = true
    socketRef.current?.close(1000, 'Page closed')
    releaseAudio()
  }, [releaseAudio])

  const handleServerMessage = (message: ServerMessage) => {
    if (message.type === 'status' && message.state) {
      setConnectionState(message.state)
      return
    }

    if (message.type === 'error') {
      setError(message.message ?? 'The voice connection encountered an error.')
      return
    }

    if (message.type === 'transcript' && message.role && message.text) {
      const { role, text } = message
      setTranscript((current) => {
        const last = current.at(-1)
        if (role === 'assistant' && last?.role === 'assistant') {
          return [...current.slice(0, -1), { ...last, text: last.text + text }]
        }

        return [
          ...current,
          {
            id: nextTranscriptId.current++,
            role,
            text,
          },
        ]
      })
    }
  }

  const schedulePlayback = (audioContext: AudioContext, data: ArrayBuffer) => {
    const pcm = new Int16Array(data)
    if (pcm.length === 0) return

    const audioBuffer = audioContext.createBuffer(1, pcm.length, 24000)
    const samples = audioBuffer.getChannelData(0)
    for (let index = 0; index < pcm.length; index += 1) {
      samples[index] = pcm[index] / 32768
    }

    const source = audioContext.createBufferSource()
    source.buffer = audioBuffer
    source.connect(audioContext.destination)
    const startAt = Math.max(audioContext.currentTime, playbackTimeRef.current)
    source.start(startAt)
    playbackTimeRef.current = startAt + audioBuffer.duration
  }

  const startConversation = async () => {
    if (startPendingRef.current) return
    startPendingRef.current = true
    startupCancelledRef.current = false
    setError('')
    setTranscript([])
    setConnectionState('connecting')

    let stream: MediaStream | undefined
    let audioContext: AudioContext | undefined
    let socket: WebSocket | undefined

    try {
      if (!navigator.mediaDevices?.getUserMedia || !window.AudioWorkletNode) {
        throw new Error('This browser does not support microphone audio capture.')
      }

      audioContext = new AudioContext({ sampleRate: 24000 })
      audioContextRef.current = audioContext
      await audioContext.resume()
      if (startupCancelledRef.current) return

      stream = await navigator.mediaDevices.getUserMedia({
        audio: {
          channelCount: 1,
          sampleRate: 24000,
          echoCancellation: true,
          noiseSuppression: true,
          autoGainControl: true,
        },
      })
      if (startupCancelledRef.current) {
        stream.getTracks().forEach((track) => track.stop())
        return
      }
      streamRef.current = stream

      await audioContext.audioWorklet.addModule(
        '/voice-assistant/pcm-capture-worklet.js',
      )
      if (startupCancelledRef.current) return

      const protocol = window.location.protocol === 'https:' ? 'wss:' : 'ws:'
      socket = new WebSocket(`${protocol}//${window.location.host}/ws/voice`)
      socket.binaryType = 'arraybuffer'
      socketRef.current = socket

      await new Promise<void>((resolve, reject) => {
        socket?.addEventListener('open', () => resolve(), { once: true })
        socket?.addEventListener(
          'error',
          () => reject(new Error('Could not connect to the voice service.')),
          { once: true },
        )
        socket?.addEventListener(
          'close',
          () => reject(new Error('The voice connection closed before it was ready.')),
          { once: true },
        )
      })

      if (startupCancelledRef.current) return
      playbackTimeRef.current = audioContext.currentTime

      socket.addEventListener('message', (event: MessageEvent<ArrayBuffer | string>) => {
        if (typeof event.data === 'string') {
          try {
            handleServerMessage(JSON.parse(event.data) as ServerMessage)
          } catch {
            setError('Received an unreadable message from the voice service.')
          }
          return
        }

        if (event.data instanceof ArrayBuffer) {
          schedulePlayback(audioContext!, event.data)
        }
      })
      socket.addEventListener('close', () => {
        if (socketRef.current === socket) {
          socketRef.current = null
          releaseAudio()
          setConnectionState('idle')
        }
      })

      const source = audioContext.createMediaStreamSource(stream)
      const captureNode = new AudioWorkletNode(
        audioContext,
        'pcm16-capture',
      )
      captureNode.port.onmessage = (event: MessageEvent<ArrayBuffer>) => {
        if (socket?.readyState === WebSocket.OPEN) {
          socket.send(event.data)
        }
      }
      source.connect(captureNode)
      captureNode.connect(audioContext.destination)
      sourceRef.current = source
      captureNodeRef.current = captureNode
      await audioContext.resume()
    } catch (caught) {
      socket?.close()
      if (socketRef.current === socket) {
        socketRef.current = null
      }
      releaseAudio()
      setConnectionState('idle')
      if (!startupCancelledRef.current) {
        setError(
          caught instanceof Error
            ? caught.message
            : 'Unable to start the voice conversation.',
        )
      }
    } finally {
      startPendingRef.current = false
    }
  }

  const isActive = connectionState !== 'idle'

  return (
    <div className="app-shell">
      <header className="topbar">
        <a className="brand" href="/voice-assistant/" aria-label="Voice Assistant home">
          <span className="brand-mark" aria-hidden="true">v</span>
          <span>Voice Studio</span>
        </a>
        <span className="environment-badge">
          <span className="badge-dot" />
          Local demo
        </span>
      </header>

      <main className="workspace">
        <section className="intro" aria-labelledby="page-title">
          <p className="eyebrow">VOICE LIVE · REAL-TIME CONVERSATION</p>
          <h1 id="page-title">A more natural way<br />to get things done.</h1>
          <p className="intro-copy">
            Start a conversation with your voice assistant. Speak naturally
            and hear responses in real time.
          </p>
        </section>

        <section className="assistant-card" aria-label="Voice conversation">
          <div className="card-header">
            <div>
              <span className="card-kicker">YOUR ASSISTANT</span>
              <h2>Voice Assistant</h2>
            </div>
            <div className={`connection-pill state-${connectionState}`}>
              <span className="connection-dot" />
              {stateLabels[connectionState]}
            </div>
          </div>

          <div className={`voice-orb-wrap state-${connectionState}`}>
            <div className="voice-orb-ring ring-outer" />
            <div className="voice-orb-ring ring-inner" />
            <div className="voice-orb">
              <svg viewBox="0 0 32 32" role="img" aria-label="Microphone">
                <rect x="11" y="4" width="10" height="17" rx="5" />
                <path d="M7 15v1a9 9 0 0 0 18 0v-1M16 25v4m-5 0h10" />
              </svg>
            </div>
            <span className="orb-caption">
              {connectionState === 'idle'
                ? 'Your assistant is ready'
                : stateLabels[connectionState]}
            </span>
          </div>

          <div className="conversation">
            <div className="conversation-heading">
              <h3>Conversation</h3>
              <span>{transcript.length === 0 ? 'Your transcript will appear here' : `${transcript.length} messages`}</span>
            </div>
            {transcript.length === 0 ? (
              <div className="empty-transcript">
                <span className="empty-icon" aria-hidden="true">✦</span>
                <p>Say hello to begin</p>
                <span>Your conversation stays in this browser session.</span>
              </div>
            ) : (
              <div className="transcript-list" aria-live="polite">
                {transcript.map((entry) => (
                  <article className={`transcript-entry ${entry.role}`} key={entry.id}>
                    <span className="transcript-role">
                      {entry.role === 'user' ? 'YOU' : 'ASSISTANT'}
                    </span>
                    <p>{entry.text}</p>
                  </article>
                ))}
              </div>
            )}
          </div>

          {error && (
            <p className="error-message" role="alert">{error}</p>
          )}

          <div className="conversation-actions">
            <button
              className="start-button"
              type="button"
              onClick={() => void startConversation()}
              disabled={isActive}
            >
              <svg viewBox="0 0 24 24" aria-hidden="true">
                <path d="M12 3a3 3 0 0 0-3 3v5a3 3 0 0 0 6 0V6a3 3 0 0 0-3-3Z" />
                <path d="M5 10v1a7 7 0 0 0 14 0v-1M12 18v3m-4 0h8" />
              </svg>
              Start conversation
            </button>
            <button
              className="end-button"
              type="button"
              onClick={endConversation}
              disabled={!isActive}
            >
              End conversation
            </button>
          </div>
          <p className="privacy-note">
            Microphone audio is streamed securely to the voice service for this
            conversation and is not saved by this page.
          </p>
        </section>

        <footer className="page-footer">
          <span>Voice interaction demonstration</span>
          <span>No account access · No password reset actions</span>
        </footer>
      </main>
    </div>
  )
}

export default App
