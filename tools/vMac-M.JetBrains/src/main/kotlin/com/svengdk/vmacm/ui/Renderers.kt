// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

package com.svengdk.vmacm.ui

import com.intellij.ui.SimpleListCellRenderer
import javax.swing.JList
import javax.swing.ListCellRenderer

/** Shows each line of a list or a choice box as the text [text] makes of its value. */
fun <T> textRenderer(text: (T) -> String): ListCellRenderer<T> = object : SimpleListCellRenderer<T>() {
    override fun customize(list: JList<out T>, value: T?, index: Int, selected: Boolean, hasFocus: Boolean) {
        setText(if (value == null) "" else text(value))
    }
}
