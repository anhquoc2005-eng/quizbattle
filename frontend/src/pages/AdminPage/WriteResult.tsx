interface WriteResultProps {
  notice: string | null
  error: string | null
  onDismiss: () => void
}

/**
 * Kết quả của thao tác ghi, hiện sau khi hộp thoại đã đóng. Đặt cuối thẻ và bám đáy màn hình, để đang xem dòng nào trong
 * danh sách dài cũng thấy. Vùng role="status" luôn có mặt thì trình đọc màn hình mới đọc nội dung thêm vào sau.
 */
export function WriteResult({ notice, error, onDismiss }: WriteResultProps) {
  return (
    <div className="sticky bottom-4" role="status">
      {(notice || error) && (
        <div className="mt-4 flex items-center justify-between gap-3 rounded-[14px] bg-raised p-3">
          <p className={`name-wrap ${error ? 'text-ink' : 'text-positive'}`}>{error ?? notice}</p>
          <button className="btn btn-ghost shrink-0" type="button" onClick={onDismiss}>
            Đóng
          </button>
        </div>
      )}
    </div>
  )
}
