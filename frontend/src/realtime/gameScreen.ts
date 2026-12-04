import type { GameError } from '../types/game'
import type { ConnectionStatus } from './GameConnectionProvider'
import type { GameState } from './gameReducer'
import { isRoomDeleted } from './sessionErrors'

export type GameScreen = 'connecting' | 'disconnected' | 'joinError' | 'roomDeleted' | 'game'

/**
 * Chọn màn hiển thị cho /play/:code và /rooms/:code/live. Thứ tự quan trọng:
 * - Phòng không còn: đứng đầu, kể cả khi đã có RoomState hay vừa mất kết nối - không còn gì để chờ hay kết nối lại.
 * - Mất kết nối hẳn: luôn hiện nút "Kết nối lại", kể cả khi chưa từng nhận RoomState.
 * - JoinRoom lỗi mà chưa có RoomState: server sẽ không bao giờ gửi RoomState nữa - phải hiện lỗi, không
 *   được rơi xuống nhánh "Đang kết nối…" (kẹt mãi).
 */
export function getScreen(connectionStatus: ConnectionStatus, state: Pick<GameState, 'status'>, lastError: GameError | null): GameScreen {
  if (lastError && isRoomDeleted(lastError)) return 'roomDeleted'
  if (connectionStatus === 'disconnected') return 'disconnected'
  if (state.status === null && lastError?.method === 'JoinRoom') return 'joinError'
  if (connectionStatus === 'connecting' || state.status === null) return 'connecting'
  return 'game'
}
