package studio.ivlis.nearclip.core.engine

/**
 * A key this device does not use any more. Members that were away open a session with it and are handed the current one: they have not followed yet after
 * two groups were merged (PROTOCOL §5.3), or after somebody was removed (§16.2). Of the key itself only what opens a session is kept.
 */
internal data class OldKey(
    val groupId: String,
    val tag: String,
    val authKey: ByteArray,
    val since: Long,
    /** Members that were not seen with the current key yet. Nobody comes back into it. */
    val waiting: Set<String>,
    /** After a merge: everybody who knows the key. */
    val members: Set<String> = emptySet(),
    /** Who was removed with this key or while it was kept, and has not come back with the current one. */
    val gone: Set<String> = emptySet(),
) {
    /** Somebody who was removed knows the key and can say that it is one of those who wait, so they have to show who they are. */
    val needsProof: Boolean get() = members.isEmpty() || gone.isNotEmpty()
    val lifetime: Long get() = if (members.isEmpty()) REPLACED_MS else MERGED_MS

    // The key goes with its tag.
    override fun equals(other: Any?): Boolean =
        other is OldKey && other.tag == tag && other.groupId == groupId && other.since == since && other.waiting == waiting && other.members == members && other.gone == gone

    override fun hashCode(): Int = tag.hashCode()

    companion object {
        private const val DAY = 86_400_000L
        private const val MERGED_MS = 30 * DAY
        private const val REPLACED_MS = 365 * DAY
        const val MOST = 16
    }
}
