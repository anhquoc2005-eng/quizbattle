import { useIsMutating, useMutation, useQueryClient } from '@tanstack/react-query'
import { useState } from 'react'
import { describeAdminError, isDuplicateRequest, isUncertain } from '../api/adminErrors'
import { ADMIN_KEY } from './useAdmin'

const UNCERTAIN_HINT = 'Chưa rõ thao tác đã được áp dụng hay chưa.'
const RESEND_HINT = 'Bấm nút xác nhận để gửi lại y nguyên, hoặc hủy rồi xem nhật ký.'

interface AdminWriteOptions<TInput> {
  send: (input: TInput, requestId: string) => Promise<void>
  /** Câu báo sau khi server áp dụng thao tác. */
  describeDone: (input: TInput) => string
  onApplied?: () => void
}

/**
 * Vòng đời của một hộp thoại ghi: mở → gửi (có thể gửi lại) → đóng.
 * - requestId sinh khi MỞ hộp: gửi lại dùng mã cũ nên không bị áp dụng hai lần; mở lại là thao tác mới nên có mã mới.
 *   crypto.randomUUID chỉ có trên HTTPS hoặc localhost.
 * - Sau lỗi mạng hoặc 5xx, `uncertain` giữ tới khi đóng hộp, kể cả khi lần gửi lại nhận 409/429: lần gửi đầu có thể đã được
 *   áp dụng, sửa nội dung rồi gửi cùng mã sẽ bị báo "đã ghi nhận" dù nội dung mới chưa được áp dụng.
 */
export function useAdminWrite<TInput>({ send, describeDone, onApplied }: AdminWriteOptions<TInput>) {
  const queryClient = useQueryClient()
  const [requestId, setRequestId] = useState('')
  const [isOpen, setIsOpen] = useState(false)
  const [uncertain, setUncertain] = useState(false)

  const mutation = useMutation({
    mutationKey: ADMIN_KEY,
    // Không tự gửi lại, cũng không chờ có mạng rồi mới gửi (mặc định của TanStack Query): admin phải tự bấm mỗi lần gửi.
    retry: false,
    networkMode: 'always',
    mutationFn: async (variables: { input: TInput; requestId: string }) => {
      try {
        await send(variables.input, variables.requestId)
        return 'done' as const
      } catch (error) {
        if (isDuplicateRequest(error)) return 'duplicate' as const
        throw error
      }
    },
    // Lỗi cũng tải lại: lỗi không rõ kết quả có thể đã đổi dữ liệu, 403 làm trang báo mất quyền. Không trả promise ra ngoài
    // để việc tải lại chậm không giữ hộp thoại ở trạng thái đang gửi.
    onSettled: () => {
      void queryClient.invalidateQueries({ queryKey: ADMIN_KEY })
    },
  })

  function open() {
    setRequestId(crypto.randomUUID())
    setUncertain(false)
    setIsOpen(true)
    mutation.reset()
  }

  function close() {
    // <dialog> phát "close" cả khi chính code đóng nó; lần gọi thừa đó không được xóa kết quả vừa có.
    if (!isOpen) return
    setIsOpen(false)
    // Đang gửi hoặc chưa rõ kết quả thì giữ lại để báo trên trang.
    if (!mutation.isPending && !uncertain) mutation.reset()
  }

  function submit(input: TInput) {
    mutation.mutate(
      { input, requestId },
      {
        onSuccess: () => {
          setIsOpen(false)
          onApplied?.()
        },
        onError: (error) => {
          if (isUncertain(error)) setUncertain(true)
        },
      },
    )
  }

  const error = mutation.isError ? describeAdminError(mutation.error) : null
  return {
    requestId,
    isOpen,
    uncertain,
    /** Đang gửi từ hộp thoại này. */
    isPending: mutation.isPending,
    /** Có thao tác ghi bất kỳ đang gửi: khóa mọi nút mở hộp thoại, kể cả khi trình duyệt đã tự đóng hộp đang gửi. */
    isBusy: useIsMutating({ mutationKey: ADMIN_KEY }) > 0,
    /** Lỗi hiện trong hộp thoại đang mở. */
    dialogError: !isOpen || !error ? null : uncertain ? `${error} ${UNCERTAIN_HINT} ${RESEND_HINT}` : error,
    /** Kết quả hiện trên trang sau khi hộp thoại đã đóng. */
    pageError: isOpen || !error ? null : uncertain ? `${UNCERTAIN_HINT} Xem nhật ký trước khi làm lại.` : error,
    pageNotice: !mutation.isSuccess
      ? null
      : mutation.data === 'duplicate'
        ? 'Thao tác này đã được ghi nhận trước đó. Xem nhật ký để biết chi tiết.'
        : describeDone(mutation.variables.input),
    open,
    close,
    submit,
    /** Bỏ kết quả đang hiện. Chỉ gọi khi không có gì đang gửi. */
    reset: mutation.reset,
  }
}
