import i18next from 'i18next'

/**
 * Shrinks a picked image to a square-ish JPEG that fits in `maxSide` px and `maxBytes`, as a
 * contact picture: phones sync it inside the vCard, so it must stay small (the server takes
 * up to 160 KB). The quality steps down until it fits; throws if the image can't be read.
 */
export async function shrinkImage(file: Blob, maxSide = 512, maxBytes = 150 * 1024): Promise<Blob> {
  const bitmap = await createImageBitmap(file)
  try {
    const scale = Math.min(1, maxSide / Math.max(bitmap.width, bitmap.height))
    const canvas = document.createElement('canvas')
    canvas.width = Math.max(1, Math.round(bitmap.width * scale))
    canvas.height = Math.max(1, Math.round(bitmap.height * scale))
    const ctx = canvas.getContext('2d')
    if (!ctx) throw new Error(i18next.t('error.resizeUnsupported'))
    // JPEG has no transparency: what was see-through becomes white, not black.
    ctx.fillStyle = '#fff'
    ctx.fillRect(0, 0, canvas.width, canvas.height)
    ctx.drawImage(bitmap, 0, 0, canvas.width, canvas.height)
    for (const quality of [0.86, 0.75, 0.62, 0.5, 0.38]) {
      const blob = await new Promise<Blob | null>((resolve) => canvas.toBlob(resolve, 'image/jpeg', quality))
      if (blob && blob.size <= maxBytes) return blob
    }
    throw new Error(i18next.t('error.pictureTooLarge'))
  } finally {
    bitmap.close()
  }
}
