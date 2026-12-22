package org.hyperstarit.twentyfourseven.sync

import kotlinx.serialization.json.Json
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive
import kotlinx.serialization.json.contentOrNull
import org.hyperstarit.twentyfourseven.data.db.OutboxEntity

/**
 * Which queued changes can be sent now. A change the server keeps failing waits for its retry —
 * with whatever depends on it, and nothing else: one bad appointment used to hold up everything
 * the user did after it.
 */
object PendingChanges {
    /** After this many failures the user is told which change it is. */
    const val TELL_AFTER = 3

    /**
     * The changes of [queue] (in order) that may go in one request: at most one per thing, and none
     * that names a thing with an earlier change still unsent — that one may not go through, and what
     * was made on top of it would then be refused for good. They follow in the next request.
     */
    fun sendable(queue: List<OutboxEntity>, now: Long): List<OutboxEntity> {
        val unsent = HashSet<String>()
        return queue.filter { op ->
            val refs = refs(op)
            val free = op.nextAttemptAt <= now && refs.none { it in unsent }
            unsent += op.entityId
            startedSeries(op)?.let(unsent::add)
            free
        }
    }

    /** The things a change is about or built on: its own, a task's parent, the series a split starts. */
    fun refs(op: OutboxEntity): Set<String> = buildSet {
        add(op.entityId)
        val data = dataOf(op) ?: return@buildSet
        for (key in listOf("parentId", "id")) data.text(key)?.let(::add)
    }

    /** "This and following" makes a new series: changes to that one come after it. */
    fun startedSeries(op: OutboxEntity): String? = if (op.op == Ops.FOLLOWING_UPDATE) dataOf(op)?.text("id") else null

    private fun dataOf(op: OutboxEntity): JsonObject? = op.data?.let { runCatching { Json.parseToJsonElement(it) as? JsonObject }.getOrNull() }

    private fun JsonObject.text(key: String) = (this[key] as? JsonPrimitive)?.contentOrNull
}
