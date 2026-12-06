using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using TaskMgrLite.ViewModels;

namespace TaskMgrLite.Core;


/// <summary>
/// 无依赖自检套件入口。各测试按功能拆在 SelfTest.Tree / TreeOrder / Snapshot / Ports / Core / Architecture。
/// </summary>
public static partial class SelfTest
{
    private static int _passed;
    private static int _failed;

    public static int Run()
    {
        _passed = 0;
        _failed = 0;

        Check("pre-order + depth", PreOrder);
        Check("collapse hides subtree", CollapseHidesSubtree);
        Check("collapse keeps the node itself", CollapseKeepsNode);
        Check("child born while parent collapsed", ChildBornWhileCollapsed);
        Check("child born while collapsed, then expand", ChildBornWhileCollapsedThenExpand);
        Check("child dies while parent collapsed", ChildDiesWhileCollapsed);
        Check("parent dies, children become roots", ParentDiesChildrenBecomeRoots);
        Check("pid 0 is never a parent", PidZeroIsNeverParent);
        Check("young parent does not adopt older child", YoungParentDoesNotAdoptOlderChild);
        Check("older parent adopts child", OlderParentAdoptsChild);
        Check("duplicate pid keeps oldest as parent", DuplicatePidKeepsOldest);
        Check("pid reuse does not inherit collapse", PidReuseDoesNotInheritCollapse);
        Check("cycle terminates and emits once", CycleTerminates);
        Check("deep chain does not overflow", DeepChain);
        Check("collapsed set pruned on death", CollapsePrunedOnDeath);
        Check("last child death releases collapse", LastChildDeathReleasesCollapse);
        Check("parent dies while collapsed", ParentDiesWhileCollapsed);
        Check("stale or leaf toggle is rejected", ToggleRejectsStaleOrLeaf);
        Check("selection moves to collapsed ancestor", SelectionMovesToCollapsedAncestor);
        Check("selection stays outside collapsed subtree", SelectionStaysOutsideCollapsedSubtree);
        Check("collapse set supports explicit expand", CollapseSetExplicit);
        Check("leaf explicit expand is rejected", LeafExplicitExpandRejected);
        Check("ui state round-trips", UiStateRoundTrip);
        Check("ui state rejects stale", UiStateRejectsStale);
        Check("ui state rejects bad version", UiStateRejectsBadVersion);
        Check("ui state rejects malformed and oversized", UiStateRejectsMalformedAndOversized);
        Check("ui state rejects path outside root", UiStateRejectsPathOutsideRoot);
        Check("ui state accepts legacy json", UiStateAcceptsLegacyJson);
        Check("ui state drops unknown sort key", UiStateDropsUnknownSortKey);
        Check("elevation args preserve flags and path", ElevationArguments);
        Check("process identity reads own create time", ProcessIdentityReadsOwnCreateTime);
        Check("port owner identity resolves matching create time", PortOwnerIdentityResolvesMatchingCreateTime);
        Check("port owner identity rejects unknown pid", PortOwnerIdentityRejectsUnknownPid);
        Check("port owner identity rejects failed query", PortOwnerIdentityRejectsFailedQuery);
        Check("port owner identity rejects reused pid", PortOwnerIdentityRejectsReusedPid);
        Check("port owner identity excludes system pids", PortOwnerIdentityExcludesSystemPids);
        Check("port owner identity queries each distinct pid once", PortOwnerIdentityQueriesEachDistinctPidOnce);
        Check("restore keeps view mode with search", UiStateNormalizeKeepsMode);
        Check("sort next flips same key", SortNextFlipsSameKey);
        Check("sort next resets on new key", SortNextResetsOnNewKey);
        Check("sort state only reaches the flat view", SortStateModeGate);
        Check("sort first numeric click is descending", SortFirstNumericDescending);
        Check("sort first text click is ascending", SortFirstTextAscending);
        Check("sort command line is disabled", SortCommandLineDisabled);
        Check("network port diff is silent when unchanged", NetworkPortDiffSilentWhenUnchanged);
        Check("network port diff updates state without collection event", NetworkPortDiffStateOnly);
        Check("network port diff inserts and removes", NetworkPortDiffInsertRemove);
        Check("network port diff moves reordered rows", NetworkPortDiffReorder);
        Check("ok cache never expires", OkCacheNeverExpires);
        Check("negative cache expires at 30s", NegativeCacheExpiresAt30s);
        Check("error cache expires at 30s", ErrorCacheExpiresAt30s);
        Check("terminal cache statuses do not expire", TerminalCacheStatusesDoNotExpire);
        Check("cache timestamp refreshes", CacheTimestampRefreshes);
        Check("command line cache keeps lru bound", CommandLineCacheKeepsLruBound);
        Check("collapsed set bounded under churn", CollapseBoundedUnderChurn);
        Check("visible list sync inserts and moves", VisibleListSyncWorks);
        Check("visible list sync random churn", VisibleListSyncRandomChurn);
        Check("flatten steady state allocates nothing", FlattenSteadyStateDoesNotAllocate);
        Check("random forest matches oracle", RandomForestMatchesOracle);
        Check("tree kill plan is post-order", TreeKillPlanIsPostOrder);
        Check("tree kill plan rejects stale roots", TreeKillPlanRejectsStaleRoots);
        Check("tree kill plan handles cycles", TreeKillPlanHandlesCycles);
        Check("kill guards block system and self", KillGuardsBlockSystemAndSelf);
        Check("kill error classification", KillErrorClassification);
        Check("kill report summarizes failures", KillReportSummarizesFailures);
        Check("lru cache evicts least recently used", LruCacheEvictsLeastRecentlyUsed);
        Check("command line unicode string parser", CommandLineUnicodeParser);
        Check("search filter matches name and pid", SearchFilterMatches);
        Check("details status and display", DetailsStatusAndDisplay);
        Check("details error classification", DetailsErrorClassification);
        Check("file time formatting", FileTimeFormatting);
        Check("explorer select arguments", ExplorerSelectArguments);
        Check("row start time display", RowStartTimeDisplay);
        Check("collector dispose waits for worker", CollectorDisposeGuard);
        Check("command line buffer grows safely", CommandLineBufferGrow);
        Check("snapshot slot owns release", SnapshotSlotOwnership);
        Check("parse into validates bounds", ParseIntoBounds);
        Check("bulk visible sync resets once", BulkVisibleSync);
        Check("fake data never uses native lazy load", FakeDataNativeGuard);
        Check("tree default order is name then pid", TreeDefaultOrderIsNameThenPid);
        Check("tree default options keep input order", TreeDefaultOptionsKeepInputOrder);
        Check("tree sibling sort by numeric columns", TreeSiblingSortNumericColumns);
        Check("tree sibling sort by text and pid", TreeSiblingSortTextAndPid);
        Check("tree sibling sort breaks ties by pid", TreeSiblingSortTieBreaksByPid);
        Check("tree sibling sort ignores input order", TreeSiblingSortIsInputOrderIndependent);
        Check("tree sibling order is sticky between snapshots", TreeSiblingOrderIsStickyBetweenSnapshots);
        Check("tree sibling order under filter change", TreeSiblingOrderUnderFilterChange);
        Check("tree sibling order after reappearing rows", TreeSiblingOrderReappearingRowsResort);
        Check("tree sibling order after a parent exits", TreeSiblingOrderAfterParentExit);
        Check("tree sibling order when the filter widens", TreeSiblingOrderWhenFilterWidens);
        Check("tree sibling order keeps a late promoted row last", TreeSiblingOrderPromotedRowWithLatePosition);
        Check("tree sibling sort handles large groups", TreeSiblingSortLargeGroups);
        Check("tree sibling sort matches linq oracle", SiblingSortMatchesLinqOracle);
        Check("tree filter rebuilds the forest", TreeFilterRebuildsForest);
        Check("tree filter matches pid", TreeFilterMatchesPid);
        Check("tree filter combines with sort and collapse", TreeFilterCombinesWithSortAndCollapse);
        Check("tree filter with no match or blank term", TreeFilterNoMatchAndBlank);
        Check("tree filter skips cycle fallback", TreeFilterSkipsCycleFallback);
        Check("tree filter does not leak into kill plan", TreeFilterDoesNotLeakIntoKillPlan);
        Check("tree filter grows past initial capacity", TreeFilterGrowsPastInitialCapacity);
        Check("tree order steady state allocates nothing", TreeOrderSteadyStateAllocatesNothing);
        Check("sibling comparer treats nan consistently", SiblingComparerNaNIsConsistent);
        Check("visible list sync forced replace", VisibleListSyncForcedReplace);
        Check("core does not reference ui types", CoreDoesNotReferenceUiTypes);
        Check("enum failure log is throttled", EnumFailureLogThrottle);
        Check("port status prefers error over denied", PortStatusAggregation);
        Check("port table log only on change", PortTableLogOnlyOnChange);
        Check("row table applies snapshot and reuses rows", RowTableAppliesSnapshot);
        Check("row table treats pid reuse as a new row", RowTableTreatsPidReuseAsNewRow);
        Check("row table loads items and maps pids", RowTableLoadsItemsAndMapsPids);
        Check("tree visibility rebuilds tree and flat", TreeVisibilityRebuildsTreeAndFlat);
        Check("tree visibility prunes leaf collapse", TreeVisibilityPrunesLeafCollapse);
        Check("tree visibility keeps collapse while filtering", TreeVisibilityKeepsCollapseWhileFiltering);
        Check("status text counts and sort suffix", StatusTextCountsAndSort);
        Check("disk reader rejects short return length", DiskReaderRejectsShortReturnLength);
        Check("disk reader rejects implausible rate", DiskReaderRejectsImplausibleRate);
        Check("page index clamps at boundaries", PageIndexClampsAtBoundaries);
        Check("page index moves by page size", PageIndexMovesByPageSize);
        Check("compute page size has sane fallback", ComputePageSizeHasSaneFallback);
        Check("type-ahead append resets after timeout", TypeAheadAppendResetsAfterTimeout);
        Check("type-ahead find match wraps from current position", TypeAheadFindMatchWrapsFromCurrentPosition);
        Check("type-ahead find match is case-insensitive and multi-char", TypeAheadFindMatchIsCaseInsensitiveAndMultiChar);
        Check("type-ahead find match handles no selection", TypeAheadFindMatchHandlesNoSelection);

        Log.WriteLine($"[test] {_passed} passed, {_failed} failed");
        return _failed;
    }
}
