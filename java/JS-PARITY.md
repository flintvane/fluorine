# JS test parity

Each JS `it(...)` was read and ported as its own Java test when the behaviour is distinct. Status is one of: ported, merged into (an existing Java test asserts the same behaviour), or deliberate difference (also listed in `java/README.md`).

## execute.test.js

| JS case | Status | Java counterpart or reason |
|---|---|---|
| runs inline and returns before queued work | ported | `ExecuteParityTest.runsInlineAndReturnsBeforeQueuedWork` |
| runs inside a paused reaction and restores the outer pause | ported | `ExecuteParityTest.runsInsideAPausedReactionAndRestoresTheOuterPause` |
| refuses to run while another reaction is recording | ported | `ExecuteParityTest.refusesToRunWhileAnotherReactionIsRecording` |
| refuses to run while another scheduler is current | ported | `ExecuteParityTest.refusesToRunWhileAnotherSchedulerIsCurrent` |
| does nothing once shutdown has begun | ported | `ExecuteParityTest.doesNothingOnceShutdownHasBegun` |
| records reads, logs exceptions, and starts unpaused | ported | `ExecuteParityTest.recordsReadsLogsExceptionsAndStartsUnpaused` |
| restores the outer reaction after an inner exception | ported | `ExecuteParityTest.restoresTheOuterReactionAfterAnInnerException` |
| merges a nested run of the same reaction into the outer run | ported | `ExecuteParityTest.mergesANestedRunOfTheSameReactionIntoTheOuterRun` |
| keeps a different inline reaction's reads separate | ported | `ExecuteParityTest.keepsADifferentInlineReactionsReadsSeparate` |
| runs the lambda once per nested call and queues one run after the outermost | ported | `ExecuteParityTest.runsTheLambdaOncePerNestedCallAndQueuesOneRunAfterTheOutermost` |
| replaces a waiting run, then a later trigger queues one new run | ported | `ExecuteParityTest.replacesAWaitingRunThenALaterTriggerQueuesOneNewRun` |
| runs nothing when the reaction is disposed | ported | `ExecuteParityTest.runsNothingWhenTheReactionIsDisposed` |

## reaction.test.js

| JS case | Status | Java counterpart or reason |
|---|---|---|
| follows the full-name example, including a branch that drops a dependency | ported | `ReactionParityTest.followsTheFullNameExampleIncludingABranchThatDropsADependency` |
| keeps a subscription when the register is read both normally and paused | ported | `ReactionParityTest.keepsASubscriptionWhenTheRegisterIsReadBothNormallyAndPaused` |
| drops a register that is read only inside pause | ported | `ReactionParityTest.dropsARegisterThatIsReadOnlyInsidePause` |
| sees its own write at once and queues one later run | ported | `ReactionParityTest.seesItsOwnWriteAtOnceAndQueuesOneLaterRun` |
| coalesces triggers that arrive before the run and keeps the first queue position | ported | `ReactionParityTest.coalescesTriggersThatArriveBeforeTheRunAndKeepsTheFirstQueuePosition` |
| sends a self-trigger to the end of the queue | ported | `ReactionParityTest.sendsASelfTriggerToTheEndOfTheQueue` |
| sees several writes from one reaction together | ported | `ReactionParityTest.seesSeveralWritesFromOneReactionTogether` |
| reports current and recording around a pause | ported | `ReactionParityTest.reportsCurrentAndRecordingAroundAPause` |
| resumes after a scope is disposed and ignores a second dispose | ported | `ReactionParityTest.resumesAfterAScopeIsDisposedAndIgnoresASecondDispose` |
| returns a paused read and restores recording when the function throws | ported | `ReactionParityTest.returnsAPausedReadAndRestoresRecordingWhenTheFunctionThrows` |
| nests pauses and ends an undisposed pause with the run | ported | `ReactionParityTest.nestsPausesAndEndsAnUndisposedPauseWithTheRun` |
| does nothing outside a reaction | ported | `ReactionParityTest.doesNothingOutsideAReaction` |
| still triggers writes made while paused | ported | `ReactionParityTest.stillTriggersWritesMadeWhilePaused` |
| treats a null lambda as empty and ignores null actions | ported | `ReactionParityTest.treatsANullLambdaAsEmptyAndIgnoresNullActions` |
| detaches a disposed reaction, including a run that was already queued | ported | `ReactionParityTest.detachesADisposedReactionIncludingARunThatWasAlreadyQueued` |
| finishes a run that disposes itself and ignores reads after that | ported | `ReactionParityTest.finishesARunThatDisposesItselfAndIgnoresReadsAfterThat` |
| keeps registers read before an exception and keeps the loop going | ported | `ReactionParityTest.keepsRegistersReadBeforeAnExceptionAndKeepsTheLoopGoing` |
| logs a rejected promise returned by a lambda | deliberate difference | Java reactions return void; there is no promise to reject. |
| logs a queued action and continues with the next item | ported | `ReactionParityTest.logsAQueuedActionAndContinuesWithTheNextItem` |
| disposes every reaction on clear and on reactor dispose | ported | `ReactionParityTest.disposesEveryReactionOnClearAndOnReactorDispose` |

## reactiveArray.test.js

| JS case | Status | Java counterpart or reason |
|---|---|---|
| starts from a length or an iterable and does not need a scheduler | deliberate difference | JS creates empty slots from a length alone; Java requires a non-null fill value for a non-empty array because collections reject null. `ReactiveArrayParityTest.startsFromALengthOrAnIterableAndDoesNotNeedAScheduler`, `CollectionNullTest.constructorsRejectNullInitialElementsKeysAndValues`. |
| copies an iterable and keeps later edits of the source off the array | ported | `ReactiveArrayParityTest.copiesAnIterableAndKeepsLaterEditsOfTheSourceOffTheArray` |
| rejects a missing source, null, a non-iterable, a bad length, and bad options | ported | `ReactiveArrayParityTest.rejectsABadLengthAndNullSource` |
| keeps a name and compares slots with a custom equals | ported | `ReactiveArrayParityTest.keepsANameAndComparesSlotsWithACustomEquals` |
| does not subscribe or notify while it is constructed | ported | `ReactiveArrayParityTest.doesNotSubscribeOrNotifyWhileItIsConstructed` |
| replaces one slot and leaves the others where they are | ported | `ReactiveArrayParityTest.replacesOneSlotAndLeavesTheOthersWhereTheyAre` |
| keeps an equal write and the stored instance | ported | `ReactiveArrayParityTest.keepsAnEqualWriteAndTheStoredInstance` |
| treats NaN as equal and -0 as distinct from 0 | ported | `ReactiveArrayParityTest.treatsNaNAsEqualAndNegativeZeroAsDistinctFromZero` |
| rejects an index outside the array and publishes nothing | ported | `ReactiveArrayParityTest.rejectsAnIndexOutsideTheArrayAndPublishesNothing` |
| walks a snapshot, so a write during iteration does not change the walk | ported | `ReactiveArrayParityTest.walksASnapshotSoAWriteDuringIterationDoesNotChangeTheWalk` |
| refuses whole-array assignment | ported | `ReactiveArrayParityTest.refusesWholeArrayAssignment` |
| lets a throwing equals reach the writer and store nothing | ported | `ReactiveArrayParityTest.letsAThrowingEqualsReachTheWriterAndStoreNothing` |
| reruns whole-array readers when a slot changes, not on an equal write | ported | `ReactiveArrayParityTest.rerunsWholeArrayReadersWhenASlotChangesNotOnAnEqualWrite` |
| notifies only the slot that changed | ported | `ReactiveArrayParityTest.notifiesOnlyTheSlotThatChanged` |
| treats -0 as slot 0 and does not subscribe an index that can never exist | ported | `ReactiveArrayParityTest.treatsNegativeZeroIndexAsSlotZeroAndDoesNotSubscribeAnIndexThatCanNeverExist` |
| reports an uncaught out-of-range read and does not subscribe it | ported | `ReactiveArrayParityTest.reportsAnUncaughtOutOfRangeReadAndDoesNotSubscribeIt` |
| enumeration subscribes to the whole array, even when the walk stops early | ported | `ReactiveArrayParityTest.enumerationSubscribesToTheWholeArrayEvenWhenTheWalkStopsEarly` |
| does not subscribe when code reads a picture | ported | `ReactiveArrayParityTest.doesNotSubscribeWhenCodeReadsAPicture` |
| coalesces several writes into one scheduled run and does not run them inline | ported | `ReactiveArrayParityTest.coalescesSeveralWritesIntoOneScheduledRunAndDoesNotRunThemInline` |
| a reaction that writes without reading is not scheduled again | ported | `ReactiveArrayParityTest.aReactionThatWritesWithoutReadingIsNotScheduledAgain` |
| sees the final picture when a run writes several times | ported | `ReactiveArrayParityTest.seesTheFinalPictureWhenARunWritesSeveralTimes` |
| does not subscribe a read made while recording is paused | ported | `ReactiveArrayParityTest.doesNotSubscribeAReadMadeWhileRecordingIsPaused` |
| does not run a disposed reaction, including one already queued | ported | `ReactiveArrayParityTest.doesNotRunADisposedReactionIncludingOneAlreadyQueued` |
| does not run reactions after the reactor is disposed | ported | `ReactiveArrayParityTest.doesNotRunReactionsAfterTheReactorIsDisposed` |
| keeps an old picture intact after later writes | ported | `ReactiveArrayParityTest.keepsAnOldPictureIntactAfterLaterWrites` |
| reuses the picture when a write is equal | ported | `ReactiveArrayParityTest.reusesThePictureWhenAWriteIsEqual` |
| diffs updated slots in index order, and added or removed only across lengths | ported | `ReactiveArrayParityTest.diffsUpdatedSlotsInIndexOrder` |
| treats a null previous as empty and rejects a foreign value | deliberate difference | `ReactiveArrayParityTest.treatsANullPreviousAsEmpty`. JS allows null elements, keys and values; Java collections reject null with NullPointerException. `CollectionNullTest.constructorsRejectNullInitialElementsKeysAndValues`. |

## reactiveDictionary.test.js

| JS case | Status | Java counterpart or reason |
|---|---|---|
| starts empty or from entries and does not need a scheduler | ported | `ReactiveDictionaryParityTest.startsEmptyOrFromEntriesAndDoesNotNeedAScheduler` |
| copies an iterable and keeps later edits of the source off the dictionary | ported | `ReactiveDictionaryParityTest.copiesEntriesAndKeepsLaterEditsOfTheSourceOffTheDictionary` |
| rejects null, a non-iterable, a bad entry, a null key, and bad options | ported | `ReactiveDictionaryParityTest.rejectsANullSource` |
| keeps a name, the first key instance, and compares values with valueEquals | ported | `ReactiveDictionaryParityTest.keepsANameAndTheFirstKeyInstance` |
| orders keys with compare and does not consult keyEquals | deliberate difference | Java has no sorted option on ReactiveDictionary; ordering is ReactiveSortedDictionary. |
| does not subscribe or notify while it is constructed | ported | `ReactiveDictionaryParityTest.doesNotSubscribeOrNotifyWhileItIsConstructed` |
| adds, replaces, and removes keys, and keeps insertion order | ported | `ReactiveDictionaryParityTest.addsReplacesAndRemovesKeysAndKeepsInsertionOrder` |
| stores null and undefined, and tells a missing key from a stored undefined | deliberate difference | JS allows null; Java collections reject null with NullPointerException, and a missing dictionary key or empty queue returns Optional.empty(). `CollectionNullTest.constructorsRejectNullInitialElementsKeysAndValues`, `CollectionNullTest.singleWritesRejectNullWithoutChangingCollections`. |
| treats NaN as one key and -0 as distinct from 0 | ported | `ReactiveDictionaryParityTest.treatsNaNAsOneKeyAndNegativeZeroAsDistinctFromZero` |
| keeps the stored key when a value is replaced | ported | `ReactiveDictionaryParityTest.keepsTheStoredKeyWhenAValueIsReplaced` |
| rejects a null key and a bad apply without publishing | merged into | `CollectionNullTest.bulkWritesContainingNullLeaveCollectionsUnchangedAndNotifyNothing`, `CollectionNullTest.nullLookupsAndRemovalsThrowWithoutRecordingDependencies`, `ReactiveDictionaryParityTest.applyRejectsABadRecipeWithoutPublishing`. |
| applies removed, then added, then updated, as one net change | ported | `ReactiveDictionaryParityTest.appliesRemovedThenAddedThenUpdatedAsOneNetChange` |
| walks a snapshot, so a write during iteration does not change the walk | ported | `ReactiveDictionaryParityTest.walksASnapshotSoAWriteDuringIterationDoesNotChangeTheWalk` |
| refuses whole-dictionary assignment | ported | `ReactiveDictionaryParityTest.refusesWholeDictionaryAssignment` |
| lets a throwing comparer reach the writer and store nothing | ported | `ReactiveDictionaryParityTest.letsAThrowingComparerReachTheWriterAndStoreNothing` |
| reruns whole-dictionary readers when the picture changes, not on an equal write | ported | `ReactiveDictionaryParityTest.rerunsWholeDictionaryReadersWhenThePictureChangesNotOnAnEqualWrite` |
| splits presence from the value, and leaves another key alone | ported | `ReactiveDictionaryParityTest.splitsPresenceFromTheValueAndLeavesAnotherKeyAlone` |
| subscribes a missing key and runs again when that key appears | deliberate difference | `ReactiveDictionaryParityTest.subscribesAMissingKeyAndRunsAgainWhenThatKeyAppears`. JS allows lookup of null keys or values; Java lookup of null throws NullPointerException without recording a dependency. `CollectionNullTest.nullLookupsAndRemovalsThrowWithoutRecordingDependencies`. |
| subscribes get before it throws for a missing key | ported | `ReactiveDictionaryParityTest.subscribesGetBeforeItThrowsForAMissingKey` |
| clear notifies keys that were present and leaves an absent key alone | ported | `ReactiveDictionaryParityTest.clearNotifiesKeysThatWerePresentAndLeavesAnAbsentKeyAlone` |
| apply notifies presence only for keys the net change adds or removes | ported | `ReactiveDictionaryParityTest.applyNotifiesPresenceOnlyForKeysTheNetChangeAddsOrRemoves` |
| enumeration and keys subscribe to the whole dictionary | ported | `ReactiveDictionaryParityTest.enumerationSubscribesToTheWholeDictionary` |
| does not subscribe when code reads a picture | ported | `ReactiveDictionaryParityTest.doesNotSubscribeWhenCodeReadsAPicture` |
| coalesces several writes into one scheduled run and does not run them inline | ported | `ReactiveDictionaryParityTest.coalescesSeveralWritesIntoOneScheduledRun` |
| a reaction that writes without reading is not scheduled again | ported | `ReactiveDictionaryParityTest.aReactionThatWritesWithoutReadingIsNotScheduledAgain` |
| sees the final picture when a run writes several times | ported | `ReactiveDictionaryParityTest.seesTheFinalPictureWhenARunWritesSeveralTimes` |
| does not subscribe a read made while recording is paused | ported | `ReactiveDictionaryParityTest.doesNotSubscribeAReadMadeWhileRecordingIsPaused` |
| does not run a disposed reaction, including one already queued | ported | `ReactiveDictionaryParityTest.doesNotRunADisposedReactionIncludingOneAlreadyQueued` |
| does not run reactions after the reactor is disposed | ported | `ReactiveDictionaryParityTest.doesNotRunReactionsAfterTheReactorIsDisposed` |
| keeps an old picture intact after later writes | ported | `ReactiveDictionaryParityTest.keepsAnOldPictureIntactAfterLaterWrites` |
| reuses the picture when a write is equal | ported | `ReactiveDictionaryParityTest.rerunsWholeDictionaryReadersWhenThePictureChangesNotOnAnEqualWrite` |
| diffs unsorted changes as removals and updates, then additions | merged into | `ReactiveDictionaryParityTest.diffsChangesAndTreatsANullPreviousAsEmpty` |
| diffs a sorted dictionary in key order | deliberate difference | This JS case is the sorted option on ReactiveDictionary; Java uses ReactiveSortedDictionary. |
| treats a null previous as empty and rejects a picture from another dictionary | ported | `ReactiveDictionaryParityTest.diffsChangesAndTreatsANullPreviousAsEmpty` |

## reactiveHashedDictionary.test.js

| JS case | Status | Java counterpart or reason |
|---|---|---|
| constructs empty or from entries, keeping first value and rejecting null keys | deliberate difference | `OtherCollectionsParityTest.hashedDictionaryConstructsAndKeepsStoredKey`. JS allows null elements, keys and values; Java collections reject null with NullPointerException. `CollectionNullTest.constructorsRejectNullInitialElementsKeysAndValues`. |
| follows custom keyEquals/keyHash (including constant/negative hashes) and keeps stored key | merged into | `ReactiveHashedDictionaryTest.hashedDictionaryFineGrainedSignalsCustomHashAndDiff` |
| diffs accurately across collisions, shares untouched branches, and rejects cross-owner diff | merged into | `JavaCollectionFixesTest.diffRejectsAPictureFromAnotherCollectionExceptOnListsArraysAndQueues` |
| supports atomic apply and matches a reference Map under constant hash + random edits | merged into | `JavaCollectionFixesTest.sortedAndHashedCollectionsMatchReferenceCollectionsAcrossRandomEdits` |
| subscribes granularly to presence, value, paused reads, and get-before-throw | ported | `OtherCollectionsParityTest.hashedDictionaryPresenceOnly` |
| exposes Version static property | deliberate difference | Java exposes the snapshot as a nested class, not a static Version property. |

## reactiveHashedSet.test.js

| JS case | Status | Java counterpart or reason |
|---|---|---|
| constructs empty or from items, keeping first instance and supporting null/NaN/objects | deliberate difference | `OtherCollectionsParityTest.hashedSetConstructsAndKeepsFirst`. JS allows null elements, keys and values; Java collections reject null with NullPointerException. `CollectionNullTest.constructorsRejectNullInitialElementsKeysAndValues`. |
| follows custom equals and hash, including constant and negative hashes | merged into | `ReactiveHashedSetTest.hashedSetFineGrainedSignalsCustomHashCollisionsAndDiff` |
| works with custom equals even when hash is omitted | merged into | `JavaCollectionFixesTest.sortedAndHashedCollectionsMatchReferenceCollectionsAcrossRandomEdits` |
| reports net added, removed, and updated (replaced instance) in diff | merged into | `OtherCollectionsParityTest.hashedSetSubscriptionsAndDiff` |
| matches a reference Set across 400 randomized edits with mixed hashes | merged into | `JavaCollectionFixesTest.sortedAndHashedCollectionsMatchReferenceCollectionsAcrossRandomEdits` |
| triggers whole-set and per-element presence reactions accurately | ported | `OtherCollectionsParityTest.hashedSetSubscriptionsAndDiff` |
| exposes Version static property | deliberate difference | Java exposes the snapshot as a nested class, not a static Version property. |

## reactiveList.test.js

| JS case | Status | Java counterpart or reason |
|---|---|---|
| starts empty or from an iterable and does not need a scheduler | ported | `ReactiveListParityTest.startsEmptyOrFromAnIterableAndDoesNotNeedAScheduler` |
| copies an iterable and keeps later edits of the source off the list | ported | `ReactiveListParityTest.copiesAnIterableAndKeepsLaterEditsOfTheSourceOffTheList` |
| rejects null, a non-iterable, and a bad options value | ported | `ReactiveListParityTest.rejectsNullInitialContents` |
| keeps a name and compares elements with a custom equals | ported | `ReactiveListParityTest.keepsANameAndComparesElementsWithACustomEquals` |
| does not subscribe or notify while it is constructed | ported | `ReactiveListParityTest.doesNotSubscribeOrNotifyWhileItIsConstructed` |
| inserts at the start, middle, and end | ported | `ReactiveListParityTest.insertsAtTheStartMiddleAndEnd` |
| rejects an insert outside 0..count and leaves the list | ported | `ReactiveListParityTest.rejectsAnInsertOutsideTheListAndLeavesTheList` |
| removes the first match and reports a miss | ported | `ReactiveListParityTest.removesTheFirstMatchAndReportsAMiss` |
| removes by index and rejects an index outside the list | ported | `ReactiveListParityTest.removesByIndexAndRejectsAnIndexOutsideTheList` |
| replaces an element, keeps an equal write, and rejects a bad index | ported | `ReactiveListParityTest.replacesAnElementKeepsAnEqualWriteAndRejectsABadIndex` |
| treats NaN as equal and -0 as distinct from 0 | ported | `ReactiveListParityTest.treatsNaNAsEqualAndNegativeZeroAsDistinctFromZero` |
| walks a snapshot, so a write during iteration does not change the walk | ported | `ReactiveListParityTest.walksASnapshotSoAWriteDuringIterationDoesNotChangeTheWalk` |
| reruns count and value readers when the picture changes, not on an equal write | ported | `ReactiveListParityTest.rerunsCountAndValueReadersWhenThePictureChangesNotOnAnEqualWrite` |
| follows indexes across an insert and leaves earlier positions alone | ported | `ReactiveListParityTest.followsIndexesAcrossAnInsertAndLeavesEarlierPositionsAlone` |
| follows indexes across a removal, including a position that becomes absent | ported | `ReactiveListParityTest.followsIndexesAcrossARemovalIncludingAPositionThatBecomesAbsent` |
| skips a shifted position whose value is still equal | ported | `ReactiveListParityTest.skipsAShiftedPositionWhoseValueIsStillEqual` |
| notifies only the replaced position, and presence only when a count crosses | ported | `ReactiveListParityTest.notifiesOnlyTheReplacedPositionAndPresenceOnlyWhenACountCrosses` |
| runs a past-end read when a later write makes that position present | ported | `ReactiveListParityTest.runsAPastEndReadWhenALaterWriteMakesThatPositionPresent` |
| subscribes a past-end read that the reaction does not catch | ported | `ReactiveListParityTest.subscribesAPastEndReadThatTheReactionDoesNotCatch` |
| does not subscribe a negative index | ported | `ReactiveListParityTest.doesNotSubscribeANegativeIndex` |
| tracks presence across copies, replacement, and clear | ported | `ReactiveListParityTest.tracksPresenceAcrossCopiesReplacementAndClear` |
| clear notifies the whole list, occupied positions, and values that were present | ported | `ReactiveListParityTest.clearNotifiesTheWholeListOccupiedPositionsAndValuesThatWerePresent` |
| does nothing when clear is called on an empty list | ported | `ReactiveListParityTest.doesNothingWhenClearIsCalledOnAnEmptyList` |
| reads the whole list from indexOf, including when that index does not move | ported | `ReactiveListParityTest.readsTheWholeListFromIndexOfIncludingWhenThatIndexDoesNotMove` |
| enumeration subscribes to the whole list, even when the walk is empty or stops early | ported | `ReactiveListParityTest.enumerationSubscribesToTheWholeListEvenWhenTheWalkIsEmptyOrStopsEarly` |
| does not subscribe when code reads a picture | ported | `ReactiveListParityTest.doesNotSubscribeWhenCodeReadsAPicture` |
| coalesces several writes into one scheduled run and does not run them inline | ported | `ReactiveListParityTest.coalescesSeveralWritesIntoOneScheduledRunAndDoesNotRunThemInline` |
| a reaction that writes without reading is not scheduled again | ported | `ReactiveListParityTest.aReactionThatWritesWithoutReadingIsNotScheduledAgain` |
| sees the final picture when a run writes several times | ported | `ReactiveListParityTest.seesTheFinalPictureWhenARunWritesSeveralTimes` |
| does not subscribe a read made while recording is paused | ported | `ReactiveListParityTest.doesNotSubscribeAReadMadeWhileRecordingIsPaused` |
| does not run a disposed reaction, including one already queued | ported | `ReactiveListParityTest.doesNotRunADisposedReactionIncludingOneAlreadyQueued` |
| does not run reactions after the reactor is disposed | ported | `ReactiveListParityTest.doesNotRunReactionsAfterTheReactorIsDisposed` |
| keeps an old picture intact after later writes | ported | `ReactiveListParityTest.keepsAnOldPictureIntactAfterLaterWrites` |
| reuses the picture when a write is equal | ported | `ReactiveListParityTest.rerunsCountAndValueReadersWhenThePictureChangesNotOnAnEqualWrite` |
| diffs updated, added, and removed entries in index order | ported | `ReactiveListParityTest.diffsUpdatedAddedAndRemovedEntriesInIndexOrder` |
| shows a middle insert as updates at the shifted indexes and an add at the tail | ported | `ReactiveListParityTest.showsAMiddleInsertAsUpdatesAtTheShiftedIndexesAndAnAddAtTheTail` |
| treats a null previous as empty and rejects a foreign value | deliberate difference | `ReactiveListParityTest.treatsANullPreviousAsEmpty`. JS allows null elements, keys and values; Java collections reject null with NullPointerException. `CollectionNullTest.constructorsRejectNullInitialElementsKeysAndValues`. |
| distinguishes null and undefined, including presence | deliberate difference | JS allows null; Java collections reject null with NullPointerException, and a missing dictionary key or empty queue returns Optional.empty(). `CollectionNullTest.constructorsRejectNullInitialElementsKeysAndValues`, `CollectionNullTest.singleWritesRejectNullWithoutChangingCollections`. |
| removes only the first of several equal elements | ported | `ReactiveListParityTest.removesOnlyTheFirstOfSeveralEqualElements` |
| rejects negative and non-integer indexes without publishing | ported | `ReactiveListParityTest.rejectsNegativeIndexesWithoutPublishing` |
| refuses whole-list assignment | ported | `ReactiveListParityTest.refusesWholeListAssignment` |
| lets a throwing equals reach the writer and store nothing | ported | `ReactiveListParityTest.letsAThrowingEqualsReachTheWriterAndStoreNothing` |

## reactiveMultiDictionary.test.js

| JS case | Status | Java counterpart or reason |
|---|---|---|
| starts empty or from pairs and does not need a scheduler | ported | `OtherCollectionsParityTest.multiStartsEmptyOrFromPairs` |
| copies an iterable and keeps later edits of the source off the multi-dictionary | merged into | `OtherCollectionsParityTest.multiStartsEmptyOrFromPairs` |
| rejects null, a non-iterable, a bad pair, a null key, and bad options | merged into | `OtherCollectionsParityTest.multiStartsEmptyOrFromPairs` |
| keeps a name, the first instances, and compares with keyEquals and valueEquals | merged into | `OtherCollectionsParityTest.multiStartsEmptyOrFromPairs` |
| orders keys and values with compare and does not consult equals | ported | `OtherCollectionsParityTest.multiTreatsNegativeZeroAsDistinct` |
| does not subscribe or notify while it is constructed | merged into | `OtherCollectionsParityTest.multiStartsEmptyOrFromPairs` |
| adds, removes, and clears pairs and keeps insertion order | ported | `OtherCollectionsParityTest.multiAddsRemovesAndClearsPairs` |
| distinguishes a missing key, a stored undefined, and null | deliberate difference | JS allows null; Java collections reject null with NullPointerException, and a missing dictionary key or empty queue returns Optional.empty(). `CollectionNullTest.constructorsRejectNullInitialElementsKeysAndValues`, `CollectionNullTest.singleWritesRejectNullWithoutChangingCollections`. |
| treats NaN as one value and -0 as distinct from 0 | ported | `OtherCollectionsParityTest.multiDictionaryNanKeysAndValuesUnify` |
| keeps the stored key and value when set sees an equal pair | merged into | `OtherCollectionsParityTest.multiAddsRemovesAndClearsPairs` |
| appends new keys and leaves survivors in insertion order | merged into | `OtherCollectionsParityTest.multiAddsRemovesAndClearsPairs` |
| replaces the pairs in one write and leaves them unchanged when apply is rejected | merged into | `OtherCollectionsParityTest.multiAddsRemovesAndClearsPairs` |
| runs removed before added, and an instance swap is not aligned back | merged into | `OtherCollectionsParityTest.multiAddsRemovesAndClearsPairs` |
| walks a snapshot, so a write during iteration does not change the walk | merged into | `OtherCollectionsParityTest.multiDictionarySubscriptionsAndDiff` |
| refuses whole-collection assignment through value, setValue, and exchange | ported | `OtherCollectionsParityTest.multiRefusesWholeAssignment` |
| lets a throwing comparer reach the writer and store nothing | merged into | `OtherCollectionsParityTest.multiAddsRemovesAndClearsPairs` |
| reruns whole-collection readers when the picture changes, not on an equal write | merged into | `OtherCollectionsParityTest.multiGroupReadRerunsWhenADifferentValueUnderThatKeyChanges` |
| splits key presence from the group, and leaves another key alone | ported | `OtherCollectionsParityTest.multiKeyPresenceSeparateFromGroup` |
| subscribes a missing key and runs again when any value appears under it | deliberate difference | `OtherCollectionsParityTest.multiKeyPresenceSeparateFromGroup`. JS allows lookup of null keys or values; Java lookup of null throws NullPointerException without recording a dependency. `CollectionNullTest.nullLookupsAndRemovalsThrowWithoutRecordingDependencies`. |
| clear notifies keys that were present and leaves an absent key alone | ported | `OtherCollectionsParityTest.multiClearNotifiesPresentKeys` |
| notifies presence only for keys the net change adds or removes | merged into | `RegressionBugsTest.multiDictionaryContainsKeySubscribesToPresenceOnly` |
| a group read reruns when a different value under that key changes | ported | `OtherCollectionsParityTest.multiGroupReadRerunsWhenADifferentValueUnderThatKeyChanges` |
| enumeration and keys subscribe to the whole multi-dictionary | ported | `OtherCollectionsParityTest.multiDictionaryNanKeysAndValuesUnify` |
| does not subscribe when code reads a picture or the sort flags | merged into | `OtherCollectionsParityTest.multiKeepsOldPicture` |
| coalesces several writes into one scheduled run and does not run them inline | merged into | `OtherCollectionsParityTest.multiWriterIsNotRescheduled` |
| a reaction that writes without reading is not scheduled again | ported | `OtherCollectionsParityTest.multiWriterIsNotRescheduled` |
| sees the final picture when a run writes several times | merged into | `OtherCollectionsParityTest.multiKeepsOldPicture` |
| does not subscribe a read made while recording is paused | merged into | `OtherCollectionsParityTest.multiWriterIsNotRescheduled` |
| does not run a disposed reaction, including one already queued | merged into | `ReactiveQueueParityTest.doesNotRunADisposedReaction` |
| does not run reactions after the reactor is disposed | merged into | `ReactiveQueueParityTest.doesNotRunReactionsAfterTheReactorIsDisposed` |
| keeps an old picture intact after later writes | ported | `OtherCollectionsParityTest.multiKeepsOldPicture` |
| reuses the empty picture after the last pair leaves | merged into | `OtherCollectionsParityTest.multiKeepsOldPicture` |
| diffs unsorted pairs as removals then additions, in enumeration order | merged into | `OtherCollectionsParityTest.multiDictionarySubscriptionsAndDiff` |
| diffs a sorted multi-dictionary in key order and value order | ported | `OtherCollectionsParityTest.sortedDictionaryOrderAndPresence` |
| treats a null previous as empty and rejects a picture from another multi-dictionary | merged into | `OtherCollectionsParityTest.multiDictionarySubscriptionsAndDiff` |

## reactiveQueue.test.js

| JS case | Status | Java counterpart or reason |
|---|---|---|
| starts empty or from an iterable and does not need a scheduler | ported | `ReactiveQueueParityTest.startsEmptyOrFromAnIterable` |
| copies an iterable, keeps duplicates, and ignores later edits of the source | ported | `ReactiveQueueParityTest.copiesAnIterableKeepsDuplicatesAndIgnoresLaterEdits` |
| rejects null, a non-iterable, and a bad options value | ported | `ReactiveQueueParityTest.rejectsNull` |
| has no picture and does not compare elements | deliberate difference | Java exposes the queue snapshot through value(); there is no separate no-picture queue. |
| does not subscribe or notify while it is constructed | ported | `ReactiveQueueParityTest.doesNotSubscribeWhileConstructed` |
| is first in, first out, and can add or take at either end | ported | `ReactiveQueueParityTest.isFirstInFirstOutAndCanAddOrTakeAtEitherEnd` |
| distinguishes an empty pop from a stored undefined, null, NaN, or -0 | deliberate difference | `ReactiveQueueParityTest.distinguishesAnEmptyPopFromStoredValues`. JS allows null elements, keys and values; Java collections reject null with NullPointerException. `CollectionNullTest.constructorsRejectNullInitialElementsKeysAndValues`. |
| clears every element and leaves an empty queue alone | ported | `ReactiveQueueParityTest.clearsEveryElementAndLeavesAnEmptyQueueAlone` |
| takes each element once from either end | ported | `ReactiveQueueParityTest.takesEachElementOnceFromEitherEnd` |
| wakes the head only when that end changes, and the tail and count on their own | ported | `ReactiveQueueParityTest.wakesTheHeadOnlyWhenThatEndChanges` |
| takes buffered items one per run and runs once more when the pop finds the queue empty | ported | `ReactiveQueueParityTest.takesBufferedItemsOnePerRunAndRunsOnceMoreWhenThePopFindsTheQueueEmpty` |
| follows the same run counts at the tail | ported | `ReactiveQueueParityTest.followsTheSameRunCountsAtTheTail` |
| drains a queue in one run and follows up once | ported | `ReactiveQueueParityTest.takesBufferedItemsOnePerRunAndRunsOnceMoreWhenThePopFindsTheQueueEmpty` |
| wakes a waiting reader at either end when an element is added to an empty queue | ported | `ReactiveQueueParityTest.wakesAWaitingReaderAtEitherEndWhenAnElementIsAddedToAnEmptyQueue` |
| subscribes count, including while the queue is empty, and again on every size change | ported | `ReactiveQueueParityTest.subscribesCountIncludingWhileEmptyAndAgainOnEverySizeChange` |
| subscribes an empty pop that throws, then delivers the next push | ported | `ReactiveQueueParityTest.subscribesAnEmptyPopThatThrowsThenDeliversTheNextPush` |
| still schedules a follow-up when the same run pushes and then pops | ported | `ReactiveQueueParityTest.stillSchedulesAFollowUpWhenTheSameRunPushesAndThenPops` |
| drops the head watch when a later run does not pop | ported | `ReactiveQueueParityTest.dropsTheHeadWatchWhenALaterRunDoesNotPop` |
| a paused pop consumes the element and does not subscribe | ported | `ReactiveQueueParityTest.aPausedPopConsumesTheElementAndDoesNotSubscribe` |
| does not run a disposed reaction, including one already queued | ported | `ReactiveQueueParityTest.doesNotRunADisposedReaction` |
| does not run reactions after the reactor is disposed | ported | `ReactiveQueueParityTest.doesNotRunReactionsAfterTheReactorIsDisposed` |
| writes record nothing, so a reaction that only writes is not scheduled again | ported | `ReactiveQueueParityTest.aReactionThatOnlyWritesIsNotScheduledAgain` |
| sees the final count when a run changes the size several times | ported | `ReactiveQueueParityTest.seesTheFinalCountWhenARunChangesTheSizeSeveralTimes` |
| coalesces several writes into one scheduled run and does not run them inline | ported | `ReactiveQueueParityTest.coalescesSeveralWritesIntoOneScheduledRun` |
| lets an outside pop take the element a waiting reaction would have taken | merged into | `ReactiveQueueParityTest.sharesItemsBetweenReactionsSoEachElementIsTakenOnce` |
| shares items between reactions so each element is taken once | ported | `ReactiveQueueParityTest.sharesItemsBetweenReactionsSoEachElementIsTakenOnce` |

## reactiveSet.test.js

| JS case | Status | Java counterpart or reason |
|---|---|---|
| starts empty or from an iterable and does not need a scheduler | ported | `ReactiveSetParityTest.startsEmptyOrFromAnIterable` |
| keeps the first instance, copies the iterable, and accepts an options object | ported | `ReactiveSetParityTest.keepsTheFirstInstanceAndCopiesTheIterable` |
| rejects null, a non-iterable, and a bad options value | ported | `ReactiveSetParityTest.rejectsNull` |
| orders a sorted set with compare and does not consult equals | deliberate difference | Java has no sorted option on ReactiveSet; ordering is ReactiveSortedSet. |
| does not subscribe or notify while it is constructed | ported | `ReactiveSetParityTest.doesNotSubscribeWhileConstructed` |
| adds, removes, and clears, and keeps insertion order | ported | `ReactiveSetParityTest.addsRemovesAndClears` |
| keeps the stored instance when the element is added or set again | ported | `ReactiveSetParityTest.keepsTheStoredInstanceWhenAddedAgain` |
| treats NaN as one element and -0 as distinct from 0 | ported | `ReactiveSetParityTest.treatsNaNAsOneElementAndNegativeZeroAsDistinct` |
| distinguishes null and undefined | deliberate difference | JS allows null; Java collections reject null with NullPointerException, and a missing dictionary key or empty queue returns Optional.empty(). `CollectionNullTest.constructorsRejectNullInitialElementsKeysAndValues`, `CollectionNullTest.singleWritesRejectNullWithoutChangingCollections`. |
| replaces the whole set in one write and leaves it unchanged when apply is rejected | ported | `ReactiveSetParityTest.replacesTheWholeSetInOneWrite` |
| runs removed, then added, then updated, and publishes one picture | ported | `ReactiveSetParityTest.runsRemovedThenAddedThenUpdated` |
| walks a snapshot, so a write during iteration does not change the walk | merged into | `ReactiveSetParityTest.keepsAnOldPictureIntact` |
| refuses whole-set assignment through value, setValue, and exchange | ported | `ReactiveSetParityTest.refusesWholeSetAssignment` |
| lets a throwing equals or compare reach the writer and store nothing | ported | `ReactiveSetParityTest.letsAThrowingEqualsReachTheWriter` |
| reruns whole-set readers when the picture changes, not on an equal write | ported | `ReactiveSetParityTest.rerunsWholeSetReadersWhenThePictureChanges` |
| notifies presence only for the element that was added or removed | ported | `ReactiveSetParityTest.notifiesPresenceOnlyForTheElementThatWasAddedOrRemoved` |
| clear notifies elements that were present and leaves an absent element alone | ported | `ReactiveSetParityTest.clearNotifiesElementsThatWerePresent` |
| an instance update notifies the whole set and not presence | ported | `ReactiveSetParityTest.anInstanceUpdateNotifiesTheWholeSetAndNotPresence` |
| set notifies presence only for elements the membership change added or removed | ported | `ReactiveSetParityTest.notifiesPresenceOnlyForTheElementThatWasAddedOrRemoved` |
| enumeration subscribes to the whole set, even when the walk is empty or stops early | merged into | `ReactiveSetParityTest.rerunsWholeSetReadersWhenThePictureChanges` |
| does not subscribe when code reads a picture | ported | `ReactiveSetParityTest.doesNotSubscribeWhenCodeReadsAPicture` |
| coalesces several writes into one scheduled run and does not run them inline | ported | `ReactiveSetParityTest.coalescesSeveralWrites` |
| a reaction that writes without reading is not scheduled again | ported | `ReactiveSetParityTest.writerIsNotScheduledAgain` |
| sees the final picture when a run writes several times | merged into | `ReactiveSetParityTest.coalescesSeveralWrites` |
| does not subscribe a read made while recording is paused | ported | `ReactiveSetParityTest.pausedReadDoesNotSubscribe` |
| does not run a disposed reaction, including one already queued | ported | `ReactiveSetParityTest.disposedReactionDoesNotRun` |
| does not run reactions after the reactor is disposed | ported | `ReactiveSetParityTest.disposedReactionDoesNotRun` |
| keeps an old picture intact after later writes | ported | `ReactiveSetParityTest.keepsAnOldPictureIntact` |
| reuses the empty picture and the current picture when nothing changes | ported | `ReactiveSetParityTest.reusesThePictureWhenNothingChanges` |
| diffs unsorted changes as removals and updates, then additions | ported | `ReactiveSetParityTest.diffsAndTreatsNullPreviousAsEmpty` |
| diffs a sorted set in compare order | deliberate difference | This JS case is the sorted option on ReactiveSet; Java uses ReactiveSortedSet. |
| treats a null previous as empty and rejects a picture from another set | ported | `ReactiveSetParityTest.diffsAndTreatsNullPreviousAsEmpty` |

## reactiveSortedDictionary.test.js

| JS case | Status | Java counterpart or reason |
|---|---|---|
| constructs empty or from entries, keeping first value and sorting by key | ported | `OtherCollectionsParityTest.sortedDictionaryConstructsSortedByKey` |
| rejects null keys and accepts null/undefined values | deliberate difference | JS allows null; Java collections reject null with NullPointerException, and a missing dictionary key or empty queue returns Optional.empty(). `CollectionNullTest.constructorsRejectNullInitialElementsKeysAndValues`, `CollectionNullTest.singleWritesRejectNullWithoutChangingCollections`. |
| keeps stored key instance on value update and propagates throwing valueEquals | merged into | `OtherCollectionsParityTest.sortedDictionaryOrderAndPresence` |
| diffs in comparer order, shares blocks, and rejects cross-owner diff | merged into | `JavaCollectionFixesTest.diffRejectsAPictureFromAnotherCollectionExceptOnListsArraysAndQueues` |
| supports atomic apply and exchange | ported | `OtherCollectionsParityTest.sortedDictionaryRefusesWholeAssignment` |
| matches a reference Map across 400 randomized edits | merged into | `JavaCollectionFixesTest.sortedAndHashedCollectionsMatchReferenceCollectionsAcrossRandomEdits` |
| subscribes granularly to presence vs value and subscribes before get throws | ported | `OtherCollectionsParityTest.sortedDictionaryGetSubscribesBeforeThrow` |
| exposes Version static property | deliberate difference | Java exposes the snapshot as a nested class, not a static Version property. |

## reactiveSortedSet.test.js

| JS case | Status | Java counterpart or reason |
|---|---|---|
| constructs empty or from items, keeping first instance and sorting in order | ported | `OtherCollectionsParityTest.sortedSetConstructsSorted` |
| rejects null or non-iterable items and invalid options | merged into | `OtherCollectionsParityTest.sortedSetConstructsSorted` |
| sorts null first with default compare | deliberate difference | JS sorts stored null first; Java collections reject null with NullPointerException. The non-null ordering is covered by `OtherCollectionsParityTest.sortedSetConstructsSorted` and rejection by `CollectionNullTest.constructorsRejectNullInitialElementsKeysAndValues`. |
| supports descending comparer for enumeration and diff | ported | `OtherCollectionsParityTest.sortedSetDescendingComparer` |
| keeps held pictures immutable and shares untouched blocks across edits | ported | `OtherCollectionsParityTest.sortedSetKeepsOldPicture` |
| throws ReactiveException when diffing pictures from different sets | merged into | `JavaCollectionFixesTest.diffRejectsAPictureFromAnotherCollectionExceptOnListsArraysAndQueues` |
| supports clear, set (keeping stored instances), and atomic apply | ported | `OtherCollectionsParityTest.sortedSetClearSetAndSizes` |
| builds, sorts, and empties cleanly for every size 0..60 | ported | `OtherCollectionsParityTest.sortedSetClearSetAndSizes` |
| matches a reference Set across 400 randomized edits | merged into | `JavaCollectionFixesTest.sortedAndHashedCollectionsMatchReferenceCollectionsAcrossRandomEdits` |
| triggers whole-set and per-element presence reactions accurately | ported | `OtherCollectionsParityTest.sortedSetPresenceReactions` |
| exposes Version static property | deliberate difference | Java exposes the snapshot as a nested class, not a static Version property. |

## register.test.js

| JS case | Status | Java counterpart or reason |
|---|---|---|
| stores the initial value and does not trigger | ported | `RegisterParityTest.storesTheInitialValueAndDoesNotTrigger` |
| uses undefined when no initial value is given | deliberate difference | Java uses null when no initial value is given; there is no undefined. |
| keeps its name | ported | `RegisterParityTest.keepsItsName` |
| uses Object.is, so NaN matches and -0 does not match 0 | ported | `RegisterParityTest.nanMatchesAndNegativeZeroDoesNotMatchZero` |
| uses a custom equals function | ported | `RegisterParityTest.usesACustomEqualsFunction` |
| lets a throwing equals reach the writer and stores nothing | ported | `RegisterParityTest.letsAThrowingEqualsReachTheWriterAndStoresNothing` |
| rejects an equals option that is not a function | deliberate difference | Java equality is a typed BiPredicate, so a non-function cannot be passed. |
| setValue reports whether the value changed and exchange does not subscribe | ported | `RegisterParityTest.setValueReportsWhetherTheValueChangedAndExchangeDoesNotSubscribe` |
| subscribes on read and reruns readers when the value changes | ported | `RegisterParityTest.subscribesOnReadAndRerunsReadersWhenTheValueChanges` |
| reruns readers when triggered and ignores a paused read | ported | `RegisterParityTest.rerunsReadersWhenTriggeredAndIgnoresAPausedRead` |

## scheduler.test.js

| JS case | Status | Java counterpart or reason |
|---|---|---|
| uses the current scheduler, then the default, and throws when both are missing | ported | `SchedulerParityTest.usesTheCurrentSchedulerThenTheDefaultAndThrowsWhenBothAreMissing` |
| rejects an empty name and runs work passed to run | ported | `SchedulerParityTest.rejectsAnEmptyNameAndRunsWorkPassedToRun` |
| refuses run while another scheduler is current | ported | `SchedulerParityTest.refusesRunWhileAnotherSchedulerIsCurrent` |
| runs due reactions queued before the turn together on the first microtask | ported | `SchedulerParityTest.runsDueReactionsQueuedBeforeTheTurnTogetherOnTheFirstMicrotask` |
| does not run queued work after shutdown, and a second shutdown does nothing | ported | `SchedulerParityTest.doesNotRunQueuedWorkAfterShutdownAndASecondShutdownDoesNothing` |
| lets the running reaction finish and be the last work | ported | `SchedulerParityTest.letsTheRunningReactionFinishAndBeTheLastWork` |
| shuts every scheduler down and does not wait for the current one | ported | `SchedulerParityTest.shutsEverySchedulerDownAndDoesNotWaitForTheCurrentOne` |
| warns when no handler is attached and when a handler throws | ported | `SchedulerParityTest.warnsWhenNoHandlerIsAttachedAndWhenAHandlerThrows` |
| runs a reaction on a microtask and a delay on a timer | ported | `SchedulerParityTest.runsAReactionOnTheSchedulerThreadAndADelayOnATimer` |
| does not move time until advance is called | ported | `SchedulerParityTest.doesNotMoveTimeUntilAdvanceIsCalled` |
| drains twenty due actions in one scheduled turn | ported | `SchedulerParityTest.drainsTwentyDueActionsInOneScheduledTurn` |
| yields with setTimeout(0) when the item budget is used up, then resumes | ported | `SchedulerParityTest.yieldsWithAZeroDelayTimerWhenTheItemBudgetIsUsedUpThenResumes` |
| yields when the time budget is used up, then resumes | ported | `SchedulerParityTest.yieldsWhenTheTimeBudgetIsUsedUpThenResumes` |
| stops the batch when shutdown is called inside an item | ported | `SchedulerParityTest.stopsTheBatchWhenShutdownIsCalledInsideAnItem` |
| lets a reaction that retriggers itself yield, so shutdown can finish | ported | `SchedulerParityTest.letsAReactionThatRetriggersItselfYieldSoShutdownCanFinish` |
| rejects a negative batch budget | ported | `SchedulerParityTest.rejectsANegativeBatchBudget` |

## semantics.test.js

| JS case | Status | Java counterpart or reason |
|---|---|---|
| updates a computed register only when the result changes | ported | `SemanticsParityTest.updatesAComputedRegisterOnlyWhenTheResultChanges` |
| disposes a replaced computed value after the write | ported | `SemanticsParityTest.disposesAReplacedComputedValueAfterTheWrite` |
| leaves the computed register unchanged when the function throws | ported | `SemanticsParityTest.leavesTheComputedRegisterUnchangedWhenTheFunctionThrows` |
| records nothing when the same function is called outside a reaction | ported | `SemanticsParityTest.recordsNothingWhenTheSameFunctionIsCalledOutsideAReaction` |
| queues a reaction created by another reaction | ported | `SemanticsParityTest.queuesAReactionCreatedByAnotherReaction` |
| attributes a read inside equals to the running reaction | ported | `SemanticsParityTest.attributesAReadInsideEqualsToTheRunningReaction` |
| queues every reader without changing the value | ported | `SemanticsParityTest.queuesEveryReaderWithoutChangingTheValue` |
| does not subscribe during a trigger | ported | `SemanticsParityTest.doesNotSubscribeDuringATrigger` |

## timing.test.js

| JS case | Status | Java counterpart or reason |
|---|---|---|
| runs a delayed trigger at the earliest requested time | ported | `TimingParityTest.runsADelayedTriggerAtTheEarliestRequestedTime` |
| moves a future start to now when an ordinary trigger or a write arrives | ported | `TimingParityTest.movesAFutureStartToNowWhenAnOrdinaryTriggerOrAWriteArrives` |
| holds a queued reaction until the later suspension | ported | `TimingParityTest.holdsAQueuedReactionUntilTheLaterSuspension` |
| does not run a reaction that is only suspended | ported | `TimingParityTest.doesNotRunAReactionThatIsOnlySuspended` |
| lets a run schedule its own next time, and a hold remembers a trigger | ported | `TimingParityTest.letsARunScheduleItsOwnNextTimeAndAHoldRemembersATrigger` |
| runs at the later of a future start and a suspension | ported | `TimingParityTest.runsAtTheLaterOfAFutureStartAndASuspension` |
| clears a suspension when the reaction is disposed | ported | `TimingParityTest.clearsASuspensionWhenTheReactionIsDisposed` |
| waits to run a delayed action and drops it when shutdown begins | ported | `TimingParityTest.waitsToRunADelayedActionAndDropsItWhenShutdownBegins` |
| rejects a negative delay | ported | `TimingParityTest.rejectsANegativeDelay` |

## unwrap.test.js

| JS case | Status | Java counterpart or reason |
|---|---|---|
| reads and writes a plain register property as its value | deliberate difference | Java has no field proxies or reactive object wrapper; registers are read and written explicitly. |
| subscribes a reaction on read and reruns it on write | deliberate difference | Java has no field proxies or reactive object wrapper; registers are read and written explicitly. |
| does not subscribe a write, and leaves plain fields alone | deliberate difference | Java has no field proxies or reactive object wrapper; registers are read and written explicitly. |
| stores a register assigned to a new property and unwraps it afterwards | deliberate difference | Java has no field proxies or reactive object wrapper; registers are read and written explicitly. |
| keeps a ReactiveList property as the list | deliberate difference | Java has no field proxies or reactive object wrapper; registers are read and written explicitly. |
| throws a TypeError for null, undefined, and primitives | deliberate difference | Java has no field proxies or reactive object wrapper; registers are read and written explicitly. |
| stores registers assigned after super() and unwraps them on read | deliberate difference | Java has no field proxies or reactive object wrapper; registers are read and written explicitly. |
| reads and writes through methods, and keeps instanceof | deliberate difference | Java has no field proxies or reactive object wrapper; registers are read and written explicitly. |
| subscribes reactions to reads through the object and methods | deliberate difference | Java has no field proxies or reactive object wrapper; registers are read and written explicitly. |
| keeps a ReactiveList field as the list | deliberate difference | Java has no field proxies or reactive object wrapper; registers are read and written explicitly. |
| works for a bare ReactiveObject | deliberate difference | Java has no field proxies or reactive object wrapper; registers are read and written explicitly. |

## when.test.js

| JS case | Status | Java counterpart or reason |
|---|---|---|
| runs the action once when the predicate is already true, but not inline | ported | `WhenParityTest.runsTheActionOnceWhenThePredicateIsAlreadyTrueButNotInline` |
| waits until a later write makes the predicate true | ported | `WhenParityTest.waitsUntilALaterWriteMakesThePredicateTrue` |
| checks a predicate over several registers and ignores changes that leave it false | ported | `WhenParityTest.checksAPredicateOverSeveralRegistersAndIgnoresChangesThatLeaveItFalse` |
| does not subscribe to a register the predicate stopped reading | ported | `WhenParityTest.doesNotSubscribeToARegisterThePredicateStoppedReading` |
| fires only once and drops its reaction, so later writes do not check again | ported | `WhenParityTest.firesOnlyOnceAndDropsItsReactionSoLaterWritesDoNotCheckAgain` |
| does not run again when the action writes a register the predicate read | ported | `WhenParityTest.doesNotRunAgainWhenTheActionWritesARegisterThePredicateRead` |
| runs the action paused, so registers it reads do not become dependencies | ported | `WhenParityTest.runsTheActionPausedSoRegistersItReadsDoNotBecomeDependencies` |
| treats a truthy predicate result as true | deliberate difference | Java when takes a BooleanSupplier, so only true or false is possible. |
| accepts a null action and still discards the waiting reaction | ported | `WhenParityTest.acceptsANullActionAndStillDiscardsTheWaitingReaction` |
| is cancelled by disposing the reactor before the condition holds | ported | `WhenParityTest.isCancelledByDisposingTheReactorBeforeTheConditionHolds` |
| is cancelled by clearing the reactor, and by disposal before the first check | ported | `WhenParityTest.isCancelledByClearingTheReactorAndByDisposalBeforeTheFirstCheck` |
| creates nothing on a disposed reactor | ported | `WhenParityTest.createsNothingOnADisposedReactor` |
| reports an exception from the predicate and keeps waiting | ported | `WhenParityTest.reportsAnExceptionFromThePredicateAndKeepsWaiting` |
| reports an exception from the action, which has already been discarded | ported | `WhenParityTest.reportsAnExceptionFromTheActionWhichHasAlreadyBeenDiscarded` |
| runs on the reactor's explicit scheduler, not on another one | ported | `WhenParityTest.runsOnTheReactorsExplicitSchedulerNotOnAnotherOne` |
| uses the default scheduler when the reactor is created without one | ported | `WhenParityTest.usesTheDefaultSchedulerWhenTheReactorIsCreatedWithoutOne` |
| uses the ambient scheduler when the reactor is created during its turn | ported | `WhenParityTest.usesTheAmbientSchedulerWhenTheReactorIsCreatedDuringItsTurn` |

Totals: 254 ported, 40 merged, 38 deliberate differences, 332 rows.
