const maxSide = 1600

export function photoCanvas(width, height) {
  const scale = Math.min(1, maxSide / Math.max(width, height))
  const canvas = document.createElement('canvas')
  canvas.width = Math.max(1, Math.round(width * scale))
  canvas.height = Math.max(1, Math.round(height * scale))
  return canvas
}

export function validCoverCorners(points) {
  // All four turns must stay clockwise. This excludes crossed and collapsed edges.
  return points.every((point, index) => {
    const next = points[(index + 1) % 4]
    const after = points[(index + 2) % 4]
    return (next.x - point.x) * (after.y - next.y) - (next.y - point.y) * (after.x - next.x) > 0.0001
  })
}

export function straightenCover(source, corners) {
  const width = source.width
  const height = source.height
  const [a, b, c, d] = corners.map(({ x, y }) => ({ x: x * (width - 1), y: y * (height - 1) }))
  const distance = (from, to) => Math.hypot(to.x - from.x, to.y - from.y)
  const canvas = photoCanvas(
    Math.max(distance(a, b), distance(d, c)) + 1,
    Math.max(distance(a, d), distance(b, c)) + 1,
  )

  // Map the output rectangle back onto the four points with a projective transform.
  const x1 = b.x - c.x
  const x2 = d.x - c.x
  const x3 = a.x - b.x + c.x - d.x
  const y1 = b.y - c.y
  const y2 = d.y - c.y
  const y3 = a.y - b.y + c.y - d.y
  const determinant = x1 * y2 - x2 * y1
  const g = (x3 * y2 - x2 * y3) / determinant
  const h = (x1 * y3 - x3 * y1) / determinant
  const input = source.getContext('2d').getImageData(0, 0, width, height).data
  const context = canvas.getContext('2d')
  const result = context.createImageData(canvas.width, canvas.height)
  let offset = 0

  for (let row = 0; row < canvas.height; row++) {
    const v = row / Math.max(1, canvas.height - 1)
    for (let column = 0; column < canvas.width; column++) {
      const u = column / Math.max(1, canvas.width - 1)
      const divisor = g * u + h * v + 1
      const x = ((b.x - a.x + g * b.x) * u + (d.x - a.x + h * d.x) * v + a.x) / divisor
      const y = ((b.y - a.y + g * b.y) * u + (d.y - a.y + h * d.y) * v + a.y) / divisor
      const pixel = (Math.min(height - 1, Math.max(0, Math.round(y))) * width +
        Math.min(width - 1, Math.max(0, Math.round(x)))) * 4
      result.data[offset++] = input[pixel]
      result.data[offset++] = input[pixel + 1]
      result.data[offset++] = input[pixel + 2]
      result.data[offset++] = input[pixel + 3]
    }
  }
  context.putImageData(result, 0, 0)
  return canvas
}
