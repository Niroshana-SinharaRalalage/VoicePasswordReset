import { useCallback, useEffect, useRef, useState } from 'react'
import { createRoot } from 'react-dom/client'
import { CallClient } from '@azure/communication-calling'
import type { Call, CallAgent } from '@azure/communication-calling'
import { AzureCommunicationTokenCredential } from '@azure/communication-common'
import './style.css'

type Caller = {
  cleanupHandle: string
  callerIdentityId: string
  destinationIdentityId: string
  token: string
}

function App() {
  const [status, setStatus] = useState('Ready')
  const [microphone, setMicrophone] = useState('Not requested')
  const [error, setError] = useState('')
  const [busy, setBusy] = useState(false)
  const [canHangUp, setCanHangUp] = useState(false)
  const [callerId, setCallerId] = useState('')
  const [cleanupNeeded, setCleanupNeeded] = useState(false)
  const callRef = useRef<Call | null>(null)
  const agentRef = useRef<CallAgent | null>(null)
  const clientRef = useRef<CallClient | null>(null)
  const credentialRef = useRef<AzureCommunicationTokenCredential | null>(null)
  const cleanupHandleRef = useRef<string | null>(null)
  const cleaningRef = useRef<Promise<void> | null>(null)
  const startingRef = useRef(false)
  const mountedRef = useRef(true)

  const cleanup = useCallback(async () => {
    if (cleaningRef.current) return cleaningRef.current
    const work = (async () => {
      callRef.current = null
      setCanHangUp(false)
      const agent = agentRef.current
      agentRef.current = null
      const credential = credentialRef.current
      credentialRef.current = null
      const client = clientRef.current
      clientRef.current = null
      const disposed = await Promise.allSettled([
        agent?.dispose(),
        client?.dispose(),
      ])
      credential?.dispose()
      const handle = cleanupHandleRef.current
      if (handle) {
        const response = await fetch(`/api/browser-calling/callers/${encodeURIComponent(handle)}`, {
          method: 'DELETE',
          cache: 'no-store',
          keepalive: true,
        })
        if (!response.ok) throw new Error('Temporary caller cleanup failed.')
        cleanupHandleRef.current = null
        setCleanupNeeded(false)
      }
      if (disposed.some(result => result.status === 'rejected')) {
        throw new Error('Call resources could not be fully disposed.')
      }
    })()
    cleaningRef.current = work
    try {
      await work
    } finally {
      cleaningRef.current = null
    }
  }, [])

  useEffect(() => () => {
    mountedRef.current = false
    if (startingRef.current) return
    const call = callRef.current
    if (call) {
      void call.hangUp().catch(() => {}).then(cleanup).catch(() => {
        // The temporary identity can be removed using the documented manual cleanup.
      })
    } else {
      void cleanup().catch(() => {
        // The temporary identity can be removed using the documented manual cleanup.
      })
    }
  }, [cleanup])

  const start = async () => {
    if (startingRef.current || cleanupHandleRef.current) return
    startingRef.current = true
    setBusy(true)
    setError('')
    setStatus('Creating temporary caller')
    let stage = 'caller'
    try {
      const response = await fetch('/api/browser-calling/callers', {
        method: 'POST',
        cache: 'no-store',
      })
      if (!response.ok) throw new Error('caller')
      const caller = await response.json() as Caller
      cleanupHandleRef.current = caller.cleanupHandle
      setCleanupNeeded(true)
      setCallerId(caller.callerIdentityId)
      if (!mountedRef.current) throw new Error('Caller page closed.')
      stage = 'initialization'
      const credential = new AzureCommunicationTokenCredential(caller.token)
      credentialRef.current = credential
      const client = new CallClient()
      clientRef.current = client
      const agent = await client.createCallAgent(credential)
      agentRef.current = agent
      if (!mountedRef.current) throw new Error('Caller page closed.')
      stage = 'microphone'
      setMicrophone('Requesting permission')
      const devices = await client.getDeviceManager()
      const permission = await devices.askDevicePermission({ audio: true, video: false })
      if (!mountedRef.current) throw new Error('Caller page closed.')
      if (!permission.audio) throw new Error('microphone')
      setMicrophone('Granted')
      stage = 'calling'
      const call = agent.startCall([{ communicationUserId: caller.destinationIdentityId }])
      let connected = call.state === 'Connected'
      callRef.current = call
      setCanHangUp(true)
      setStatus(call.state)
      call.on('stateChanged', () => {
        setStatus(call.state)
        if (call.state === 'Connected') connected = true
        if (call.state === 'Disconnected') {
          if (!connected) setError('The call disconnected before it connected.')
          void cleanup().catch(() => setError('Call ended, but caller cleanup failed. Retry cleanup or use the documented manual cleanup.'))
        }
      })
    } catch {
      if (stage === 'microphone') setMicrophone('Denied or unavailable')
      setStatus('Unable to start call')
      setError(stage === 'caller'
        ? 'Unable to create a caller. Check local Development configuration.'
        : stage === 'microphone'
          ? 'Microphone permission was denied or no microphone is available.'
          : 'Unable to initialize or start the call.')
      try {
        await cleanup()
      } catch {
        setError('Call setup failed and temporary caller cleanup failed. Retry cleanup or use the documented manual cleanup.')
      }
    } finally {
      startingRef.current = false
      setBusy(false)
    }
  }

  const hangUp = async () => {
    const call = callRef.current
    if (!call) return
    setBusy(true)
    try {
      await call.hangUp()
      setStatus('Disconnected')
      await cleanup()
    } catch {
      setError('Unable to hang up or clean up the temporary caller. Check the call and retry cleanup.')
    } finally {
      setBusy(false)
    }
  }

  const retryCleanup = async () => {
    setBusy(true)
    try {
      await cleanup()
      setError('')
    } catch {
      setError('Temporary caller cleanup failed. Use the documented manual cleanup.')
    } finally {
      setBusy(false)
    }
  }

  return (
    <main>
      <h1>ACS browser calling test</h1>
      <p>Local Development only. This creates a temporary ACS caller when you start a call.</p>
      <p>Call status: <strong>{status}</strong></p>
      <p>Microphone: <strong>{microphone}</strong></p>
      {callerId && <p>Temporary caller ID: <code>{callerId}</code></p>}
      {error && <p role="alert">{error}</p>}
      <button onClick={() => void start()} disabled={busy || canHangUp || cleanupNeeded}>Call AI Assistant</button>
      <button onClick={() => void hangUp()} disabled={busy || !canHangUp}>Hang Up</button>
      <button onClick={() => void retryCleanup()} disabled={busy || canHangUp || !cleanupNeeded}>Clean up caller</button>
    </main>
  )
}

createRoot(document.getElementById('root')!).render(<App />)
