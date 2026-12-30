<script setup lang="ts">
import { ref } from 'yuri-ui';
import Counter from './counter.vue';

const count = ref(0);

function add(): void {
  count.value++;
}
</script>

<template>
  <VBox class="gap-3 p-4">
    <Label>已点击 {{ count }} 次</Label>
    <Button @click="add">加一</Button>
    <Counter />
  </VBox>
</template>
