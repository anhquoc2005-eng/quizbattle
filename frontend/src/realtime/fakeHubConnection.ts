import type { IRetryPolicy } from '@microsoft/signalr'
import { vi } from 'vitest'
import type { RoomState } from '../types/game'

// CHỈ DÙNG TRONG TEST: thay HubConnectionBuilder thật, để test quyết định lúc nào kết nối, rớt mạng hay bị từ chối.

/** Chuỗi thật mà client SignalR nhận được (xem sessionErrors.test.ts). */
export function accountRejectedError(method: string): Error {
  return new Error(`An unexpected error occurred invoking '${method}' on the server. HubException: ACCOUNT_REJECTED`)
}

/** Chuỗi thật khi gọi invoke lúc không còn kết nối. */
export function notConnectedError(): Error {
  return new Error("Cannot send data if the connection is not in the 'Connected' State.")
}

export const LOBBY_STATE: RoomState = {
  code: 'ABC123',
  status: 'Lobby',
  questionTimeLimitSeconds: 20,
  players: [],
  currentQuestion: null,
  leaderboard: [],
  isHost: true,
  playerId: null,
  hasAnsweredCurrentQuestion: null,
  serverTime: '2026-12-01T00:00:00Z',
  rewards: null,
  answeredPlayerIds: null,
}

export class FakeHubConnection {
  state = 'Disconnected'
  retryPolicy: IRetryPolicy | null = null
  readonly start = vi.fn(async () => {
    this.state = 'Connected'
  })
  readonly stop = vi.fn(async () => {
    this.state = 'Disconnected'
  })
  /** Test đặt kết quả của invoke qua đây. */
  readonly onInvoke = vi.fn<(method: string, ...args: unknown[]) => Promise<unknown>>(async () => null)

  private readonly handlers = new Map<string, (payload: unknown) => void>()
  private reconnecting: () => void = () => undefined
  private reconnected: () => void = () => undefined

  /**
   * Phải là hàm async riêng, không trả thẳng promise của onInvoke: vi.fn() tự gắn .then vào promise đó nên Node coi là đã xử
   * lý, và test không bao giờ thấy "unhandled rejection" khi code quên .catch().
   */
  async invoke(method: string, ...args: unknown[]): Promise<unknown> {
    return await this.onInvoke(method, ...args)
  }

  on(event: string, handler: (payload: unknown) => void) {
    this.handlers.set(event, handler)
  }

  onreconnecting(callback: () => void) {
    this.reconnecting = callback
  }

  onreconnected(callback: () => void) {
    this.reconnected = callback
  }

  onclose() {}

  /** Server gửi một sự kiện. */
  emit(event: string, payload: unknown) {
    this.handlers.get(event)?.(payload)
  }

  /** Như client thật: đổi state sang Reconnecting trước, rồi mới gọi onreconnecting. */
  dropConnection() {
    this.state = 'Reconnecting'
    this.reconnecting()
  }

  restoreConnection() {
    this.state = 'Connected'
    this.reconnected()
  }

  /** Client hỏi chính sách thử lại. retryReason luôn có giá trị, kể cả lần đầu (previousRetryCount = 0). */
  askRetryDelay(previousRetryCount: number) {
    return this.retryPolicy?.nextRetryDelayInMilliseconds({
      previousRetryCount,
      elapsedMilliseconds: 0,
      retryReason: new Error('Attempting to reconnect due to a unknown error.'),
    })
  }
}

/** Mọi kết nối đã tạo, theo thứ tự. configure chạy ngay khi tạo, trước start(). */
export const fakeHub = {
  connections: [] as FakeHubConnection[],
  configure: (connection: FakeHubConnection): void => void connection,
  get last(): FakeHubConnection {
    const connection = this.connections.at(-1)
    if (!connection) throw new Error('Chưa có kết nối nào được tạo')
    return connection
  },
  reset() {
    this.connections = []
    this.configure = () => undefined
  },
}

export class FakeHubConnectionBuilder {
  private readonly connection = new FakeHubConnection()

  withUrl() {
    return this
  }

  withAutomaticReconnect(policy: IRetryPolicy) {
    this.connection.retryPolicy = policy
    return this
  }

  configureLogging() {
    return this
  }

  build() {
    fakeHub.connections.push(this.connection)
    fakeHub.configure(this.connection)
    return this.connection
  }
}
