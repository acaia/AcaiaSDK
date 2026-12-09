package co.acaia.sdk.support

import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlin.coroutines.CoroutineContext

/**
 * Returns a new context whose dispatcher runs one task at a time on the default thread pool.
 *
 * An object whose mutable state is used only on such a dispatcher needs no locks, like a Swift
 * actor.
 */
@OptIn(ExperimentalCoroutinesApi::class)
internal fun confinedContext(): CoroutineContext = Dispatchers.Default.limitedParallelism(1)
