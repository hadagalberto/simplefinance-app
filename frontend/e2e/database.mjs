import { PGlite } from '@electric-sql/pglite'
import { vector } from '@electric-sql/pglite-pgvector'
import { PGLiteSocketServer } from '@electric-sql/pglite-socket'

export async function startDatabase() {
  const db = await PGlite.create({ extensions: { vector } })
  const server = new PGLiteSocketServer({ db, port: 0, host: '127.0.0.1', maxConnections: 16 })
  try {
    await server.start()
    const port = Number(new URL(`postgresql://${server.getServerConn()}`).port)
    return {
      db,
      port,
      async close() {
        await server.stop()
        await db.close()
      },
    }
  } catch (error) {
    await db.close()
    throw error
  }
}
